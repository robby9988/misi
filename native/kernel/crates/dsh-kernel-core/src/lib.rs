//! Text, terminal and physical session operations shared by native adapters.
pub mod chat;
mod diff;
mod frames;
pub mod index;
mod patch;
mod terminal;
pub mod tools;
mod winhttp;
pub mod writer;

pub use diff::{TextDiff, diff_hunks};
pub use frames::{DecodedFrameBatch, decode_zstd_frames};
pub use index::{
    build_session_index, load_valid_session_index, read_session_events_by_type_indexed,
    read_session_tail_indexed,
};
pub use patch::{HunkApplyFailure, PatchHunkInput, apply_hunks};
pub use terminal::can_evict_terminal_prefix;

use frames::{decode, invalid, read_frame};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    fs::{self, File},
    io::{self, BufRead, BufReader, ErrorKind, Read},
    path::Path,
    time::UNIX_EPOCH,
};
use zstd_safe::DCtx;

#[inline]
fn fnv1a(bytes: &[u8]) -> u64 {
    let mut h: u64 = 0xcbf29ce484222325;
    for &b in bytes {
        h ^= b as u64;
        h = h.wrapping_mul(0x100000001b3);
    }
    h
}

#[derive(Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Header {
    r#type: String,
    version: u64,
    id: String,
    created_at: u64,
    cwd: Option<String>,
    parent_session: Option<String>,
    #[serde(default)]
    is_seeded: bool,
    origin: Option<Value>,
    #[serde(default)]
    delegation_depth: u64,
    agent_preset: Option<String>,
}

fn generation(name: &str) -> Option<(u64, bool)> {
    let plain = name.strip_suffix(".zstd").unwrap_or(name);
    let base = plain.strip_suffix(".jsonl")?;
    let version = if base == "session" {
        0
    } else {
        let digits = base.strip_prefix("session.v")?;
        if digits.starts_with('0') || !digits.bytes().all(|c| c.is_ascii_digit()) {
            return None;
        }
        digits
            .parse()
            .ok()
            .filter(|&n| n <= 9_007_199_254_740_991)?
    };
    Some((version, plain != name))
}

fn select(dir: &Path, mode: u32) -> io::Result<Option<fs::DirEntry>> {
    let mut best = None;
    for file in fs::read_dir(dir)? {
        let file = file?;
        let Some(key) = generation(&file.file_name().to_string_lossy()) else {
            continue;
        };
        if (mode == 1 && !key.1) || (mode == 2 && key.1) || !file.file_type()?.is_file() {
            continue;
        }
        if best.as_ref().is_none_or(|(old, _)| key > *old) {
            best = Some((key, file));
        }
    }
    Ok(best.map(|(_, entry)| entry))
}

#[derive(Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Snapshot {
    header: Option<Header>,
    title: Option<String>,
    last_event_at: Option<u64>,
    event_count: usize,
    preview: Option<String>,
    events: Vec<Value>,
    torn_tail_truncated: bool,
}

fn excerpt(value: &Value) -> Option<String> {
    let text = value.as_str().or_else(|| {
        value
            .as_array()?
            .iter()
            .filter(|part| part["type"] != "reasoning")
            .find_map(|part| part["text"].as_str())
    })?;
    Some(text.trim().chars().take(200).collect())
}

impl Snapshot {
    fn record(&mut self, row: &[u8], version: u64, limit: usize) -> io::Result<()> {
        if self.header.is_none() {
            let header: Header = serde_json::from_slice(row)?;
            if header.r#type != "session"
                || header.version != version
                || version > 4
                || header.id.is_empty()
                || header.created_at > 9_007_199_254_740_991
                || header.delegation_depth > 9_007_199_254_740_991
            {
                return Err(invalid("invalid or unsupported session header"));
            }
            self.header = Some(header);
            return Ok(());
        }
        let event: Value = serde_json::from_slice(row)?;
        let kind = event["type"]
            .as_str()
            .ok_or_else(|| invalid("missing event type"))?;
        let data = event.get("data").unwrap_or(&event);
        self.last_event_at = [
            &event["time"],
            &event["timestamp"],
            &event["ts"],
            &event["at"],
            &data["timestamp"],
            &data["at"],
        ]
        .into_iter()
        .find_map(Value::as_u64)
        .or(self.last_event_at);
        match kind {
            "session/title" => self.title = excerpt(&data["title"]).or_else(|| excerpt(data)),
            "user/message" | "assistant/message" => {
                let message = data.get("message").unwrap_or(data);
                if let Some(text) = excerpt(&message["content"])
                    .or_else(|| excerpt(&message["text"]))
                    .or_else(|| excerpt(message))
                {
                    if kind == "user/message" && self.title.is_none() {
                        self.title = Some(text.clone());
                    }
                    self.preview = Some(text);
                }
            }
            // Tool calls, results and optional extensions retain their physical fields.
            _ => {}
        }
        self.event_count += 1;
        if limit == 0 || self.events.len() < limit {
            self.events.push(event);
        }
        Ok(())
    }
}

fn read(path: &Path, header_only: bool, limit: usize) -> io::Result<Snapshot> {
    let (version, compressed) = generation(
        path.file_name()
            .and_then(|n| n.to_str())
            .unwrap_or_default(),
    )
    .ok_or_else(|| invalid("invalid session filename"))?;
    // Startup discovery bounds both physical and decoded header reads.
    let budget = if header_only { 1024 * 1024 } else { u64::MAX };
    let mut reader = BufReader::new(File::open(path)?.take(budget));
    let mut result = Snapshot::default();
    let mut pending = Vec::new();
    if compressed {
        let mut decoder =
            DCtx::try_create().ok_or_else(|| invalid("Zstandard decoder unavailable"))?;
        while !reader.fill_buf()?.is_empty() {
            let frame = match read_frame(&mut reader) {
                Ok(frame) => frame,
                Err(err) if err.kind() == ErrorKind::UnexpectedEof => {
                    result.torn_tail_truncated = true;
                    break;
                }
                Err(err) => return Err(err),
            };
            let bytes = decode(&mut decoder, &frame, budget)?;
            for part in bytes.split_inclusive(|&b| b == b'\n') {
                pending.extend_from_slice(part);
                if pending.ends_with(b"\n") {
                    result.record(&pending, version, limit)?;
                    pending.clear();
                    if header_only {
                        break;
                    }
                }
            }
            if header_only {
                break;
            }
        }
    } else {
        while reader.read_until(b'\n', &mut pending)? != 0 {
            if !pending.ends_with(b"\n") {
                break;
            }
            result.record(&pending, version, limit)?;
            pending.clear();
            if header_only {
                break;
            }
        }
    }
    result.torn_tail_truncated |= !pending.is_empty();
    if result.header.is_none() {
        return Err(invalid("missing complete session header"));
    }
    Ok(result)
}

/// A zero limit returns all events. Summaries always cover all complete records.
pub fn read_session_snapshot(path: &Path, max_events: u32) -> io::Result<Value> {
    Ok(serde_json::to_value(read(
        path,
        false,
        max_events as usize,
    )?)?)
}

fn summary(dir: &Path, mode: u32) -> io::Result<Option<Value>> {
    let Some(entry) = select(dir, mode)? else {
        return Ok(None);
    };
    let path = entry.path();
    let header = read(&path, true, 0)?.header.unwrap();
    let updated = entry
        .metadata()?
        .modified()?
        .duration_since(UNIX_EPOCH)
        .map(|time| time.as_millis() as u64)
        .unwrap_or(header.created_at);
    Ok(Some(
        json!({"header":header,"sessionFile":path,"updatedAt":updated}),
    ))
}

/// Modes select auto, Zstandard only, or plain only. A bad session never revives a predecessor.
pub fn list_sessions(root: &Path, mode: u32) -> io::Result<Value> {
    if mode > 2 {
        return Err(invalid("invalid compression mode"));
    }
    let mut items = Vec::new();
    let mut skipped = 0usize;
    for project in fs::read_dir(root)? {
        let project = project?;
        if !project.file_type()?.is_dir() {
            continue;
        }
        let Ok(entries) = fs::read_dir(project.path()) else {
            skipped += 1;
            continue;
        };
        for entry in entries {
            let entry = entry?;
            if !entry.file_type()?.is_dir() {
                continue;
            }
            match summary(&entry.path(), mode) {
                Ok(Some(item)) => items.push(item),
                Ok(None) => (),
                Err(_) => skipped += 1,
            }
        }
    }
    items.sort_by_key(|item| std::cmp::Reverse(item["updatedAt"].as_u64()));
    Ok(json!({"items":items,"skipped":skipped}))
}
