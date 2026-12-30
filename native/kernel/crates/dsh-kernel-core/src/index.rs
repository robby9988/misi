//! Rebuildable V4 sidecar. Binary integers are little-endian u64. Frame pairs
//! store exclusive physical and plaintext ends. Event pairs store exclusive
//! plaintext ends and type bits. A record may cross multiple frames.
//! The pairs precede a JSON snapshot with no events and a trailing checksum.
//! Older caches without the snapshot are rebuilt on first use.
use crate::{
    Snapshot, fnv1a,
    frames::{decode, invalid, read_frame},
    generation,
};
use serde_json::Value;
use std::{
    fs::{self, File},
    io::{self, BufRead, BufReader, ErrorKind, Read, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
    sync::atomic::{AtomicU64, Ordering},
    time::UNIX_EPOCH,
};
use zstd_safe::DCtx;

const MAGIC: &[u8; 8] = b"DSHI\x01\0\0\0";
const START: u64 = 1;
const END: u64 = 2;

/// Extension types can share bits. Use read_type for exact selection.
pub fn event_mask(kind: &str) -> u64 {
    match kind {
        "turn/start" => START,
        "turn/end" => END,
        "user/message" => 4,
        "assistant/message" => 8,
        "session/title" => 16,
        _ => 1 << (5 + fnv1a(kind.as_bytes()) % 59),
    }
}

#[derive(Debug, PartialEq)]
struct Binding {
    file_len: u64,
    mtime_nanos: u64,
    first_hash: u64,
    compressed: bool,
}

fn next_frame(reader: &mut impl BufRead, compressed: bool) -> io::Result<Option<Vec<u8>>> {
    if reader.fill_buf()?.is_empty() {
        return Ok(None);
    }
    if compressed {
        return match read_frame(reader) {
            Err(e) if e.kind() == ErrorKind::UnexpectedEof => Ok(None),
            other => other.map(Some),
        };
    }
    let mut row = Vec::new();
    reader.read_until(b'\n', &mut row)?;
    Ok(row.ends_with(b"\n").then_some(row))
}

fn binding(path: &Path) -> io::Result<Binding> {
    let Some((4, compressed)) = generation(&path.file_name().unwrap_or_default().to_string_lossy())
    else {
        return Err(invalid("expected V4 session filename"));
    };
    let file = File::open(path)?;
    let meta = file.metadata()?;
    let first = next_frame(&mut BufReader::new(file), compressed)?
        .ok_or_else(|| invalid("missing first frame"))?;
    Ok(Binding {
        file_len: meta.len(),
        mtime_nanos: meta
            .modified()?
            .duration_since(UNIX_EPOCH)
            .map_err(|_| invalid("invalid modification time"))?
            .as_nanos()
            .try_into()
            .map_err(|_| invalid("invalid modification time"))?,
        first_hash: fnv1a(&first),
        compressed,
    })
}

#[derive(Debug)]
pub struct SessionIndex {
    source: PathBuf,
    binding: Binding,
    header_end: u64,
    latest: Option<u64>,
    snapshot: Snapshot,
    frames: Vec<(u64, u64)>,
    events: Vec<(u64, u64)>,
}

impl SessionIndex {
    /// Complete event count and greatest observed event time, in milliseconds.
    pub fn summary(&self) -> (usize, Option<u64>) {
        (self.events.len(), self.latest)
    }

    /// Plaintext byte offsets of turn starts and ends, paired with their type bit.
    pub fn turn_boundaries(&self) -> impl Iterator<Item = (u64, u64)> + '_ {
        self.ranges(START | END, 0)
            .map(|(start, _, mask)| (start, mask))
    }

    fn ranges(&self, mask: u64, first: usize) -> impl Iterator<Item = (u64, u64, u64)> + '_ {
        self.events
            .iter()
            .enumerate()
            .skip(first)
            .filter_map(move |(i, &(end, bit))| {
                let start = if i == 0 {
                    self.header_end
                } else {
                    self.events[i - 1].0
                };
                (bit & mask != 0).then_some((start, end, bit))
            })
    }

    /// Read only frames intersecting selected records. Reject a stale handle.
    pub fn read_mask(&self, mask: u64) -> io::Result<Vec<Value>> {
        self.select(mask, 0, None, 0)
    }

    fn select(
        &self,
        mask: u64,
        first: usize,
        types: Option<&[&str]>,
        limit: usize,
    ) -> io::Result<Vec<Value>> {
        self.validate()?;
        let mut reader = BufReader::new(File::open(&self.source)?);
        let mut decoder = DCtx::create();
        let mut cached = None;
        let mut bytes = Vec::new();
        let mut result = Vec::new();
        for (mut start, end, bit) in self.ranges(mask, first) {
            let mut row = Vec::new();
            while start < end {
                let i = self
                    .frames
                    .partition_point(|&(_, logical)| logical <= start);
                let (physical, logical) = self.frames[i];
                let (offset, base) = if i == 0 { (0, 0) } else { self.frames[i - 1] };
                if cached != Some(i) {
                    reader.seek(SeekFrom::Start(offset))?;
                    let frame = next_frame(&mut reader, self.binding.compressed)?
                        .ok_or_else(|| invalid("missing frame"))?;
                    if frame.len() as u64 != physical - offset {
                        return Err(invalid("frame size mismatch"));
                    }
                    bytes = if self.binding.compressed {
                        decode(&mut decoder, &frame, logical - base)?
                    } else {
                        frame
                    };
                    if bytes.len() as u64 != logical - base {
                        return Err(invalid("decoded size mismatch"));
                    }
                    cached = Some(i);
                }
                let stop = end.min(logical);
                row.extend_from_slice(&bytes[(start - base) as usize..(stop - base) as usize]);
                start = stop;
            }
            let value: Value = serde_json::from_slice(&row)?;
            if value["type"].as_str().map(event_mask) != Some(bit) {
                return Err(invalid("event type mismatch"));
            }
            if types.is_none_or(|names| matches_type(&value, names)) {
                result.push(value);
                if result.len() == limit {
                    break;
                }
            }
        }
        self.validate()?;
        Ok(result)
    }

    pub fn read_type(&self, kind: &str) -> io::Result<Vec<Value>> {
        let mut values = self.read_mask(event_mask(kind))?;
        values.retain(|event| event["type"] == kind);
        Ok(values)
    }

    fn validate(&self) -> io::Result<()> {
        if binding(&self.source)? != self.binding {
            return Err(invalid("session changed"));
        }
        Ok(())
    }

    fn encode(&self) -> io::Result<Vec<u8>> {
        let mut out = MAGIC.to_vec();
        for word in [
            self.binding.file_len,
            self.binding.mtime_nanos,
            self.binding.first_hash,
            u64::from(self.binding.compressed),
            self.header_end,
            self.latest.unwrap_or_default(),
            u64::from(self.latest.is_some()),
            self.frames.len() as u64,
            self.events.len() as u64,
        ] {
            out.extend(word.to_le_bytes());
        }
        for &(end, value) in self.frames.iter().chain(&self.events) {
            out.extend(end.to_le_bytes());
            out.extend(value.to_le_bytes());
        }
        serde_json::to_writer(&mut out, &self.snapshot)?;
        out.extend(fnv1a(&out).to_le_bytes());
        Ok(out)
    }

    fn parse(source: &Path, binding: Binding, bytes: &[u8]) -> Option<Self> {
        let (payload, checksum) = bytes.split_at_checked(bytes.len().checked_sub(8)?)?;
        if !payload.starts_with(MAGIC) || fnv1a(payload).to_le_bytes() != checksum {
            return None;
        }
        let (chunks, _) = payload[8..].as_chunks::<8>();
        let mut words = chunks.iter().copied().map(u64::from_le_bytes);
        if words.next()? != binding.file_len
            || words.next()? != binding.mtime_nanos
            || words.next()? != binding.first_hash
            || words.next()? != u64::from(binding.compressed)
        {
            return None;
        }
        let header_end = words.next()?;
        let time = words.next()?;
        let latest = match words.next()? {
            0 if time == 0 => None,
            1 => Some(time),
            _ => return None,
        };
        let frame_count = usize::try_from(words.next()?).ok()?;
        let event_count = usize::try_from(words.next()?).ok()?;
        let pairs = frame_count.checked_add(event_count)?;
        let header_size = MAGIC.len() + (chunks.len() - words.len()) * 8;
        let summary_offset = pairs.checked_mul(16)?.checked_add(header_size)?;
        let snapshot: Snapshot = serde_json::from_slice(payload.get(summary_offset..)?).ok()?;
        if snapshot.header.as_ref()?.version != 4
            || !snapshot.events.is_empty()
            || snapshot.event_count != event_count
        {
            return None;
        }
        let mut frames = Vec::with_capacity(frame_count);
        let (mut physical, mut logical) = (0, 0);
        for _ in 0..frame_count {
            let pair = (words.next()?, words.next()?);
            if pair.0 <= physical
                || pair.0 > binding.file_len
                || pair.1 < logical
                || (!binding.compressed && pair.0 != pair.1)
            {
                return None;
            }
            (physical, logical) = pair;
            frames.push(pair);
        }
        if header_end == 0 || header_end > logical {
            return None;
        }
        let mut events = Vec::with_capacity(event_count);
        let mut previous = header_end;
        for _ in 0..event_count {
            let end = words.next()?;
            let bit = words.next()?;
            if end <= previous || end > logical || !bit.is_power_of_two() {
                return None;
            }
            events.push((end, bit));
            previous = end;
        }
        Some(Self {
            source: source.into(),
            binding,
            header_end,
            latest,
            snapshot,
            frames,
            events,
        })
    }
}

/// Build from complete rows only. Publish by rename so interrupted builds leave
/// the previous sidecar intact. Session paths cannot be used as destinations.
pub fn build_session_index(session_file: &Path, index_file: &Path) -> io::Result<SessionIndex> {
    let name = index_file
        .file_name()
        .unwrap_or_default()
        .to_string_lossy()
        .to_ascii_lowercase();
    if !name.ends_with(".dshi")
        || fs::canonicalize(index_file)
            .is_ok_and(|path| fs::canonicalize(session_file).is_ok_and(|source| source == path))
        || name.contains(':')
    {
        return Err(invalid("invalid sidecar destination"));
    }
    let mut index = SessionIndex {
        source: session_file.into(),
        binding: binding(session_file)?,
        header_end: 0,
        latest: None,
        snapshot: Snapshot::default(),
        frames: Vec::new(),
        events: Vec::new(),
    };
    let mut reader = BufReader::new(File::open(session_file)?);
    let mut decoder = DCtx::create();
    let mut pending = Vec::new();
    let snapshot = &mut index.snapshot;
    let (mut physical, mut logical) = (0, 0);
    while let Some(frame) = next_frame(&mut reader, index.binding.compressed)? {
        physical += frame.len() as u64;
        let bytes = if index.binding.compressed {
            decode(&mut decoder, &frame, u64::MAX)?
        } else {
            frame
        };
        for part in bytes.split_inclusive(|&b| b == b'\n') {
            logical += part.len() as u64;
            pending.extend_from_slice(part);
            if !part.ends_with(b"\n") {
                continue;
            }
            snapshot.record(&pending, 4, 1)?;
            pending.clear();
            if let Some(event) = snapshot.events.pop() {
                let kind = event["type"]
                    .as_str()
                    .ok_or_else(|| invalid("missing event type"))?;
                index.events.push((logical, event_mask(kind)));
                index.latest = index.latest.max(snapshot.last_event_at);
            } else {
                index.header_end = logical;
            }
        }
        index.frames.push((physical, logical));
    }
    if index.header_end == 0 {
        return Err(invalid("incomplete header"));
    }
    snapshot.torn_tail_truncated = physical < index.binding.file_len || !pending.is_empty();
    index.validate()?;
    if let Some(parent) = index_file.parent()
        && let Ok(directory) = cache_directory(session_file, parent)
    {
        let _ = publish(&index, &directory.join(index_file.file_name().unwrap()));
    }
    Ok(index)
}

// Resolve existing ancestors before creating directories, including junction targets.
fn cache_directory(source: &Path, directory: &Path) -> io::Result<PathBuf> {
    let sessions_root = std::path::absolute(source)?
        .ancestors()
        .find(|path| {
            path.file_name()
                .is_some_and(|name| name.eq_ignore_ascii_case("sessions"))
        })
        .map(fs::canonicalize)
        .transpose()?;
    let source = fs::canonicalize(source)?;
    let mut missing = Vec::new();
    let mut parent = std::path::absolute(directory)?;
    if parent
        .components()
        .any(|part| part.as_os_str().eq_ignore_ascii_case("sessions"))
    {
        return Err(invalid("cache inside session tree"));
    }
    let mut resolved = loop {
        match fs::canonicalize(&parent) {
            Ok(path) => break path,
            Err(e) if e.kind() == ErrorKind::NotFound => {
                missing.push(parent.file_name().ok_or(e)?.to_owned());
                parent.pop();
            }
            Err(e) => return Err(e),
        }
    };
    let check = |path: &Path| {
        if sessions_root
            .as_ref()
            .is_some_and(|root| path.starts_with(root))
            || path
                .components()
                .any(|part| part.as_os_str().eq_ignore_ascii_case("sessions"))
        {
            return Err(invalid("cache inside session tree"));
        }
        Ok(())
    };
    check(&resolved)?;
    for name in missing.into_iter().rev() {
        resolved.push(name);
        check(&resolved)?;
        match fs::create_dir(&resolved) {
            Err(e) if e.kind() == ErrorKind::AlreadyExists => {}
            other => other?,
        }
        resolved = fs::canonicalize(&resolved)?;
        check(&resolved)?;
    }
    if Some(resolved.as_path()) == source.parent() {
        return Err(invalid("cache beside session"));
    }
    Ok(resolved)
}

fn publish(index: &SessionIndex, destination: &Path) -> io::Result<()> {
    static SEQUENCE: AtomicU64 = AtomicU64::new(0);
    let temp = destination.with_extension(format!(
        "{}.{}.tmp",
        std::process::id(),
        SEQUENCE.fetch_add(1, Ordering::Relaxed)
    ));
    let mut file = File::create_new(&temp)?;
    let result = (|| {
        file.write_all(&index.encode()?)?;
        file.flush()?;
        drop(file);
        fs::rename(&temp, destination)
    })();
    if result.is_err() {
        let _ = fs::remove_file(temp);
    }
    result
}

fn read_sidecar(path: &Path) -> io::Result<Vec<u8>> {
    let mut options = File::options();
    options.read(true);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        options.share_mode(0x7);
    }
    let mut bytes = Vec::new();
    options.open(path)?.read_to_end(&mut bytes)?;
    Ok(bytes)
}

/// Missing, damaged and outdated sidecars are cache misses.
pub fn load_valid_session_index(session_file: &Path, index_file: &Path) -> Option<SessionIndex> {
    let bytes = read_sidecar(index_file).ok()?;
    SessionIndex::parse(session_file, binding(session_file).ok()?, &bytes)
}

fn matches_type(event: &Value, names: &[&str]) -> bool {
    event["type"]
        .as_str()
        .is_some_and(|name| names.contains(&name))
}

#[derive(Clone, Copy)]
enum Query<'a> {
    Tail(usize),
    Types(&'a [&'a str], usize),
}

impl Query<'_> {
    fn indexed(self, file: &Path, cache: &Path) -> io::Result<(Snapshot, bool)> {
        let key = fnv1a(fs::canonicalize(file)?.as_os_str().as_encoded_bytes());
        let side = cache.join(format!("{key:016x}.dshi"));
        let (index, hit) = match load_valid_session_index(file, &side) {
            Some(index) => (index, true),
            None => (build_session_index(file, &side)?, false),
        };
        let events = match self {
            Self::Tail(count) => {
                index.select(u64::MAX, index.events.len().saturating_sub(count), None, 0)?
            }
            Self::Types(names, limit) => {
                let mask = names.iter().fold(0, |bits, name| bits | event_mask(name));
                index.select(mask, 0, Some(names), limit)?
            }
        };
        Ok((
            Snapshot {
                events,
                ..index.snapshot
            },
            hit,
        ))
    }

    fn run(self, file: &Path, cache: Option<&Path>) -> io::Result<Value> {
        let indexed = cache
            .filter(|dir| !dir.as_os_str().is_empty())
            .filter(|_| {
                matches!(
                    generation(&file.file_name().unwrap_or_default().to_string_lossy()),
                    Some((4, _))
                )
            })
            .and_then(|dir| self.indexed(file, dir).ok());
        let (snapshot, hit) = if let Some(result) = indexed {
            result
        } else {
            let mut snapshot = crate::read(file, false, 0)?;
            let events = &mut snapshot.events;
            match self {
                Self::Tail(count) => {
                    events.drain(..events.len().saturating_sub(count));
                }
                Self::Types(names, limit) => {
                    events.retain(|event| matches_type(event, names));
                    if limit != 0 {
                        events.truncate(limit);
                    }
                }
            }
            (snapshot, false)
        };
        let mut value = serde_json::to_value(snapshot)?;
        value["indexHit"] = hit.into();
        Ok(value)
    }
}

/// Return the last complete events in source order. Zero requests only the summary.
pub fn read_session_tail_indexed(
    session_file: &Path,
    cache_dir: Option<&Path>,
    tail_events: u32,
) -> io::Result<Value> {
    Query::Tail(tail_events as usize).run(session_file, cache_dir)
}

/// Return exact matches in source order. Zero permits all matches.
pub fn read_session_events_by_type_indexed(
    session_file: &Path,
    cache_dir: Option<&Path>,
    event_types: &[&str],
    max_events: u32,
) -> io::Result<Value> {
    Query::Types(event_types, max_events as usize).run(session_file, cache_dir)
}
