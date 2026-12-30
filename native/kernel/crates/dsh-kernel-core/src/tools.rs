//! Windows workspace tools. Only canonical local disk paths reach file readers.
use dsh_agent_loop::{
    events::{Failure, ToolOutcome},
    ports::{Call, CancelSignal, ToolPort},
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    fs::{self, File},
    io::{self, BufRead, BufReader, Read},
    os::windows::{
        ffi::{OsStrExt, OsStringExt},
        fs::MetadataExt,
        io::AsRawHandle,
    },
    path::{Component, Path, PathBuf, Prefix},
};
use windows_sys::Win32::Globalization::{CSTR_EQUAL, CompareStringOrdinal};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_ATTRIBUTE_REPARSE_POINT, GetFinalPathNameByHandleW,
};

type Result<T> = std::result::Result<T, Failure>;
const GREP_BYTES: u64 = 2 * 1024 * 1024;
const READ_BYTES: usize = 51_200;

fn invalid() -> Failure {
    Failure::new("INVALID_PATH", "Expected a valid local workspace path")
}
fn outside() -> Failure {
    Failure::new("PATH_OUTSIDE_WORKSPACE", "Path is outside the workspace")
}
fn io_error(error: io::Error) -> Failure {
    Failure::new("IO_ERROR", error.to_string())
}
fn arguments() -> Failure {
    Failure::new(
        "INVALID_ARGUMENTS",
        "Check the tool input schema and parameter limits",
    )
}
fn check_cancel(cancel: &dyn CancelSignal) -> Result<()> {
    if cancel.cause().is_some() {
        return Err(Failure::new("CANCELLED", "Workspace operation cancelled"));
    }
    Ok(())
}

fn reserved(part: &str) -> bool {
    let base = part
        .split('.')
        .next()
        .unwrap_or_default()
        .trim_end_matches(' ')
        .to_ascii_uppercase();
    matches!(
        base.as_str(),
        "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
    ) || base
        .strip_prefix("COM")
        .or_else(|| base.strip_prefix("LPT"))
        .is_some_and(|n| {
            matches!(
                n,
                "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"
            )
        })
}

// Resolve navigation before joining onto a verbatim path from canonicalize.
fn normalize(raw: &str) -> Result<PathBuf> {
    let name = raw.replace('/', "\\");
    let path = Path::new(&name);
    if name.is_empty() || name.starts_with('\\') || name.contains('\0') {
        return Err(invalid());
    }
    for (index, part) in name.split('\\').enumerate() {
        if matches!(part, "." | "..") || (index == 0 && path.is_absolute()) {
            continue;
        }
        if part.contains(':') || part.ends_with([' ', '.']) || reserved(part) {
            return Err(invalid());
        }
    }
    let mut clean = PathBuf::new();
    for component in path.components() {
        match component {
            Component::CurDir => (),
            Component::ParentDir => {
                if !clean.pop() {
                    return Err(outside());
                }
            }
            Component::Prefix(prefix) if !matches!(prefix.kind(), Prefix::Disk(_)) => {
                return Err(invalid());
            }
            _ => clean.push(component),
        }
    }
    Ok(clean)
}

fn disk(path: &Path) -> Result<u8> {
    if let Some(Component::Prefix(prefix)) = path.components().next()
        && let Prefix::VerbatimDisk(letter) | Prefix::Disk(letter) = prefix.kind()
    {
        return Ok(letter.to_ascii_uppercase());
    }
    Err(invalid())
}

fn same_component(a: Component<'_>, b: Component<'_>) -> bool {
    if a == b {
        return true;
    }
    let left: Vec<_> = a.as_os_str().encode_wide().collect();
    let right: Vec<_> = b.as_os_str().encode_wide().collect();
    // Components come from canonical Windows paths bounded by the NT path limit.
    unsafe {
        CompareStringOrdinal(
            left.as_ptr(),
            left.len() as i32,
            right.as_ptr(),
            right.len() as i32,
            1,
        ) == CSTR_EQUAL
    }
}

fn contained(root: &Path, target: &Path) -> Result<()> {
    if disk(root)? != disk(target)? {
        return Err(outside());
    }
    let mut actual = target.components().skip(1);
    for part in root.components().skip(1) {
        if !actual.next().is_some_and(|c| same_component(c, part)) {
            return Err(outside());
        }
    }
    Ok(())
}

fn parse<T: serde::de::DeserializeOwned>(call: &Call) -> Result<T> {
    let input: serde_json::Map<String, Value> =
        serde_json::from_str(&call.arguments).map_err(|_| arguments())?;
    if input.values().any(Value::is_null) {
        return Err(arguments());
    }
    serde_json::from_value(Value::Object(input)).map_err(|_| arguments())
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct ReadArgs {
    file_path: String,
    offset: Option<u64>,
    limit: Option<usize>,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct ListArgs {
    path: Option<String>,
    max_entries: Option<usize>,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct GrepArgs {
    pattern: String,
    path: Option<String>,
    include: Option<String>,
    #[serde(default)]
    case_insensitive: bool,
    max_results: Option<usize>,
}

pub struct ReadOnlyWorkspaceTools {
    workspace_root: PathBuf,
}
impl ReadOnlyWorkspaceTools {
    pub fn new(cwd: &str) -> Result<Self> {
        let root = normalize(cwd)?;
        if !root.is_absolute() {
            return Err(invalid());
        }
        let workspace_root = fs::canonicalize(root).map_err(io_error)?;
        disk(&workspace_root)?;
        if !workspace_root.is_dir() {
            return Err(invalid());
        }
        Ok(Self { workspace_root })
    }

    pub fn schema() -> Vec<Value> {
        let path = json!({"type":"string","default":"."});
        vec![
            json!({"name":"read","description":"Read numbered lines from a workspace text file.",
                "input_schema":{"type":"object","additionalProperties":false,"required":["file_path"],"properties":{
                    "file_path":{"type":"string","minLength":1},
                    "offset":{"type":"integer","minimum":1,"default":1},
                    "limit":{"type":"integer","minimum":1,"maximum":2000,"default":200}}}}),
            json!({"name":"list_dir","description":"List one workspace directory, directories first.",
                "input_schema":{"type":"object","additionalProperties":false,"properties":{
                    "path":path,"max_entries":{"type":"integer","minimum":1,"maximum":500,"default":200}}}}),
            json!({"name":"grep","description":"Find literal text recursively in workspace files up to 2 MiB.",
                "input_schema":{"type":"object","additionalProperties":false,"required":["pattern"],"properties":{
                    "path":path,"pattern":{"type":"string","minLength":1},
                    "include":{"type":"string","description":"One positive filename glob using * and ?, e.g. *.rs"},
                    "case_insensitive":{"type":"boolean","default":false},
                    "max_results":{"type":"integer","minimum":1,"maximum":200,"default":100}}}}),
        ]
    }

    fn check_target(&self, target: &Path) -> Result<()> {
        contained(&self.workspace_root, target)?;
        // NTFS can enable case sensitivity per directory. Distinct siblings can
        // then compare equal ordinally but resolve to different canonical roots.
        if !target.starts_with(&self.workspace_root) {
            let prefix: PathBuf = target
                .components()
                .take(self.workspace_root.components().count())
                .collect();
            if fs::canonicalize(prefix).map_err(io_error)? != self.workspace_root {
                return Err(outside());
            }
        }
        Ok(())
    }

    fn resolve(&self, name: &str) -> Result<PathBuf> {
        let path = normalize(name)?;
        let target = fs::canonicalize(self.workspace_root.join(path)).map_err(io_error)?;
        self.check_target(&target)?;
        Ok(target)
    }

    fn relative(&self, path: &Path) -> String {
        path.components()
            .skip(self.workspace_root.components().count())
            .collect::<PathBuf>()
            .to_string_lossy()
            .replace('\\', "/")
    }

    fn open(&self, path: &Path) -> Result<File> {
        if !path.is_file() {
            return Err(invalid());
        }
        let file = File::open(path).map_err(io_error)?;
        if !file.metadata().map_err(io_error)?.is_file() {
            return Err(invalid());
        }
        // Check the opened object again in case a directory changed during lookup.
        let mut buffer = vec![0u16; 32768];
        let count = unsafe {
            GetFinalPathNameByHandleW(
                file.as_raw_handle(),
                buffer.as_mut_ptr(),
                buffer.len() as u32,
                0,
            )
        } as usize;
        if count == 0 || count >= buffer.len() {
            return Err(invalid());
        }
        let final_path = PathBuf::from(std::ffi::OsString::from_wide(&buffer[..count]));
        self.check_target(&final_path)?;
        Ok(file)
    }

    fn read(&self, args: ReadArgs, cancel: &dyn CancelSignal) -> Result<String> {
        let offset = args.offset.unwrap_or(1);
        let limit = args.limit.unwrap_or(200);
        if offset == 0 || !(1..=2000).contains(&limit) {
            return Err(arguments());
        }
        let mut reader = BufReader::new(self.open(&self.resolve(&args.file_path)?)?);
        if reader.fill_buf().map_err(io_error)?.contains(&0) {
            return Err(binary());
        }
        let mut output = String::new();
        let mut number = 1;
        let mut emitted = 0;
        let mut line = Vec::new();
        loop {
            check_cancel(cancel)?;
            if reader.fill_buf().map_err(io_error)?.is_empty() {
                output.push_str(&format!("[End of file, {} lines]", number - 1));
                return Ok(output);
            }
            if emitted == limit {
                break;
            }
            line.clear();
            // Capture enough UTF-8 for 2,000 scalar values, even on newline-free files.
            loop {
                check_cancel(cancel)?;
                let chunk = reader.fill_buf().map_err(io_error)?;
                if chunk.is_empty() {
                    break;
                }
                let newline = memchr::memchr(b'\n', chunk);
                let len = newline.unwrap_or(chunk.len());
                if number >= offset {
                    line.extend_from_slice(&chunk[..len.min(8004 - line.len())]);
                }
                reader.consume(len + usize::from(newline.is_some()));
                if newline.is_some() {
                    break;
                }
            }
            if number >= offset {
                let text = std::str::from_utf8(&line)
                    .or_else(|error| {
                        if error.valid_up_to() >= 8000 && error.error_len().is_none() {
                            std::str::from_utf8(&line[..error.valid_up_to()])
                        } else {
                            Err(error)
                        }
                    })
                    .map_err(|_| binary())?;
                if text.contains('\0') {
                    return Err(binary());
                }
                let preview = preview(text.trim_end_matches('\r'), 2000);
                let row = format!("{number}\t{preview}\n");
                if output.len() + row.len() > READ_BYTES - 80 {
                    break;
                }
                output.push_str(&row);
                emitted += 1;
            }
            number += 1;
        }
        output.push_str(&format!("[Truncated, continue with offset={number}]"));
        Ok(output)
    }

    fn entries(&self, dir: &Path, cancel: &dyn CancelSignal) -> Result<Vec<(bool, PathBuf, u64)>> {
        let mut entries = Vec::new();
        for item in fs::read_dir(dir).map_err(io_error)? {
            check_cancel(cancel)?;
            let item = item.map_err(io_error)?;
            let name = item.file_name();
            if name.eq_ignore_ascii_case(".git")
                || name.eq_ignore_ascii_case("node_modules")
                || name.to_str().is_none_or(|s| normalize(s).is_err())
            {
                continue;
            }
            let path = item.path();
            let meta = fs::symlink_metadata(&path).map_err(io_error)?;
            if meta.file_type().is_symlink()
                || meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
            {
                continue;
            }
            if meta.is_dir() || meta.is_file() {
                entries.push((meta.is_file(), path, meta.len()));
            }
        }
        entries.sort_unstable();
        Ok(entries)
    }

    fn list(&self, args: ListArgs, cancel: &dyn CancelSignal) -> Result<String> {
        let limit = args.max_entries.unwrap_or(200);
        if !(1..=500).contains(&limit) {
            return Err(arguments());
        }
        let dir = self.resolve(args.path.as_deref().unwrap_or("."))?;
        if !dir.is_dir() {
            return Err(invalid());
        }
        let entries = self.entries(&dir, cancel)?;
        let mut output = String::new();
        for (file, path, size) in entries.iter().take(limit) {
            output.push_str(&self.relative(path));
            if *file {
                output.push_str(&format!("\t{size} bytes\n"));
            } else {
                output.push_str("/\n");
            }
        }
        if entries.len() > limit {
            output.push_str("[Truncated]");
        }
        Ok(output)
    }

    fn grep(&self, args: GrepArgs, cancel: &dyn CancelSignal) -> Result<String> {
        let limit = args.max_results.unwrap_or(100);
        if !(1..=200).contains(&limit)
            || args.pattern.is_empty()
            || args.include.as_ref().is_some_and(|s| {
                s.is_empty()
                    || s.starts_with('!')
                    || s.contains([',', '/', '\\', '\0'])
                    || s.contains(char::is_whitespace)
            })
        {
            return Err(arguments());
        }
        let root = self.resolve(args.path.as_deref().unwrap_or("."))?;
        let pattern = if args.case_insensitive {
            args.pattern.to_lowercase()
        } else {
            args.pattern
        };
        let mut stack = vec![root];
        let mut count = 0;
        let mut output = String::new();
        while let Some(path) = stack.pop() {
            check_cancel(cancel)?;
            let meta = fs::symlink_metadata(&path).map_err(io_error)?;
            if meta.file_type().is_symlink()
                || meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
            {
                continue;
            }
            if meta.is_dir() {
                self.check_target(&fs::canonicalize(&path).map_err(io_error)?)?;
                for (_, entry, _) in self.entries(&path, cancel)?.into_iter().rev() {
                    stack.push(entry);
                }
                continue;
            }
            if !meta.is_file()
                || meta.len() > GREP_BYTES
                || args.include.as_ref().is_some_and(|glob| {
                    !matches_glob(
                        glob,
                        &path.file_name().unwrap_or_default().to_string_lossy(),
                    )
                })
            {
                continue;
            }
            let mut bytes = Vec::new();
            self.open(&path)?
                .take(GREP_BYTES + 1)
                .read_to_end(&mut bytes)
                .map_err(io_error)?;
            if bytes.len() as u64 > GREP_BYTES || bytes.contains(&0) {
                continue;
            }
            let Ok(text) = std::str::from_utf8(&bytes) else {
                continue;
            };
            let mut first = true;
            for (index, line) in text.lines().enumerate() {
                let found = if args.case_insensitive {
                    line.to_lowercase().contains(&pattern)
                } else {
                    line.contains(&pattern)
                };
                if !found {
                    continue;
                }
                if count == limit {
                    output.push_str("[Truncated]");
                    return Ok(output);
                }
                if first {
                    output.push_str(&self.relative(&path));
                    output.push('\n');
                    first = false;
                }
                output.push_str(&format!("Line {}: {}\n", index + 1, preview(line, 400)));
                count += 1;
            }
        }
        if count == 0 {
            output.push_str("No matches");
        }
        Ok(output)
    }

    fn invoke(&self, call: &Call, cancel: &dyn CancelSignal) -> Result<String> {
        check_cancel(cancel)?;
        match call.name.as_str() {
            "read" => self.read(parse(call)?, cancel),
            "list_dir" => self.list(parse(call)?, cancel),
            "grep" => self.grep(parse(call)?, cancel),
            _ => Err(Failure::new("UNKNOWN_TOOL", "Unknown workspace tool")),
        }
    }
}

impl ToolPort for ReadOnlyWorkspaceTools {
    fn execute(&mut self, calls: &[Call], _: usize, cancel: &dyn CancelSignal) -> Vec<ToolOutcome> {
        calls
            .iter()
            .map(|call| match self.invoke(call, cancel) {
                Ok(text) => ToolOutcome::Success(text),
                Err(error) if error.code == "CANCELLED" => ToolOutcome::NotStarted,
                Err(error) => ToolOutcome::Failed(error),
            })
            .collect()
    }
}

fn binary() -> Failure {
    Failure::new("BINARY_FILE", "Expected a UTF-8 text file")
}

fn preview(line: &str, max: usize) -> String {
    if line.chars().nth(max).is_some() {
        line.chars().take(max - 1).chain(['…']).collect()
    } else {
        line.to_owned()
    }
}

// Match filename characters, keeping a single backtracking position for the last star.
fn matches_glob(glob: &str, name: &str) -> bool {
    let mut rest = glob;
    let mut input = name;
    let mut star = None;
    while let Some(ch) = input.chars().next() {
        if let Some(pattern) = rest.strip_prefix('*') {
            rest = pattern;
            star = Some((rest, input));
        } else if let Some(pattern) = rest.strip_prefix('?').or_else(|| rest.strip_prefix(ch)) {
            rest = pattern;
            input = &input[ch.len_utf8()..];
        } else if let Some((pattern, previous)) = star {
            let Some(next) = previous.chars().next() else {
                return false;
            };
            input = &previous[next.len_utf8()..];
            star = Some((pattern, input));
            rest = pattern;
        } else {
            return false;
        }
    }
    rest.trim_matches('*').is_empty()
}

#[cfg(test)]
mod tests;
