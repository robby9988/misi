//! Single-writer V4 persistence. Hold the lease across replay and every append.
mod sha256;
use crate::{invalid, read, select};
use serde_json::{Value, json};
use std::{
    fs::{self, File},
    io::{self, Seek, SeekFrom, Write},
    os::windows::ffi::OsStrExt,
    path::{Path, PathBuf},
    ptr::{null, null_mut},
};
use windows_sys::Win32::{Foundation::*, Storage::FileSystem::*, System::Threading::*};
use zstd_safe::{CCtx, CParameter, compress_bound};

pub struct SessionWriteLock(HANDLE);
impl SessionWriteLock {
    pub fn acquire(dir: &Path) -> io::Result<Self> {
        let path = std::path::absolute(dir.join("session.lock"))?;
        let raw = path
            .to_str()
            .ok_or_else(|| invalid("invalid session path"))?;
        let normal = if let Some(unc) = raw.strip_prefix(r"\\?\UNC\") {
            format!(r"\\{unc}")
        } else {
            raw.strip_prefix(r"\\?\").unwrap_or(raw).to_owned()
        };
        let hash = sha256::digest(normal.to_lowercase().as_bytes());
        let name: Vec<_> = format!("Local\\dsh-session-lock-{hash}\0")
            .encode_utf16()
            .collect();
        unsafe {
            let handle = CreateSemaphoreW(null(), 1, 1, name.as_ptr());
            if handle.is_null() {
                return Err(io::Error::last_os_error());
            }
            let wait = WaitForSingleObject(handle, 0);
            if wait == WAIT_OBJECT_0 {
                return Ok(Self(handle));
            }
            let err = if wait == WAIT_TIMEOUT {
                io::Error::new(io::ErrorKind::WouldBlock, "session busy")
            } else {
                io::Error::last_os_error()
            };
            CloseHandle(handle);
            Err(err)
        }
    }
}
impl Drop for SessionWriteLock {
    fn drop(&mut self) {
        unsafe {
            ReleaseSemaphore(self.0, 1, null_mut());
            CloseHandle(self.0);
        }
    }
}

pub struct V4SessionWriter {
    _lock: SessionWriteLock,
    path: PathBuf,
    compressed: bool,
    header: Option<Value>,
}

impl V4SessionWriter {
    pub fn open(
        dir: &Path,
        id: &str,
        created_at: u64,
        cwd: Option<&str>,
        compression: Option<&str>,
    ) -> io::Result<(Self, Vec<Value>)> {
        if id.is_empty()
            || created_at > 9_007_199_254_740_991
            || cwd.is_some_and(|p| !Path::new(p).is_absolute())
            || !matches!(compression, None | Some("none" | "zstd"))
        {
            return Err(invalid("invalid session header or compression"));
        }
        let dir = std::path::absolute(dir)?;
        let lock = SessionWriteLock::acquire(&dir)?;
        fs::create_dir_all(&dir)?;
        let plain = dir.join("session.v4.jsonl");
        let zstd = dir.join("session.v4.jsonl.zstd");
        let exists = select(&dir, 0)?.map(|entry| entry.path());
        let compressed = exists
            .as_ref()
            .map_or(compression != Some("none"), |p| p == &zstd);
        let path = if compressed { zstd } else { plain.clone() };
        let (header, events) = if let Some(existing) = exists {
            if existing != path
                || (compressed && plain.try_exists()?)
                || compression.is_some_and(|c| (c == "zstd") != compressed)
            {
                return Err(invalid("conflicting session generation or compression"));
            }
            let snapshot = read(&path, false, 0)?;
            if snapshot.torn_tail_truncated || snapshot.header.unwrap().id != id {
                return Err(invalid("incomplete session or mismatched id"));
            }
            (None, snapshot.events)
        } else {
            let mut header = json!({"type":"session","version":4,"id":id,"createdAt":created_at,"isSeeded":false,"delegationDepth":0});
            if let Some(cwd) = cwd {
                header["cwd"] = cwd.into()
            }
            (Some(header), vec![])
        };
        Ok((
            Self {
                _lock: lock,
                path,
                compressed,
                header,
            },
            events,
        ))
    }

    pub fn append<T: serde::Serialize>(&mut self, events: &[T]) -> io::Result<()> {
        if events.is_empty() {
            return Ok(());
        }
        let mut bytes = Vec::new();
        if let Some(header) = &self.header {
            // TS SessionLogScanner consumes a separate, single-record header frame.
            self.encode(&mut bytes, std::slice::from_ref(header))?;
        }
        self.encode(&mut bytes, events)?;
        if self.header.is_some() {
            publish(&self.path, &bytes)?;
            self.header = None;
            Ok(())
        } else {
            let mut file = File::options().write(true).open(&self.path)?;
            transaction(&mut file, |file| file.write_all(&bytes))
        }
    }

    fn encode<T: serde::Serialize>(&self, output: &mut Vec<u8>, rows: &[T]) -> io::Result<()> {
        let mut plain = Vec::new();
        let target = if self.compressed {
            &mut plain
        } else {
            &mut *output
        };
        for row in rows {
            serde_json::to_writer(&mut *target, row)?;
            target.push(b'\n');
        }
        if self.compressed {
            let mut encoded = Vec::with_capacity(compress_bound(plain.len()));
            let mut ctx = CCtx::create();
            ctx.set_parameter(CParameter::ChecksumFlag(true))
                .and_then(|_| ctx.compress2(&mut encoded, &plain))
                .map_err(|e| invalid(zstd_safe::get_error_name(e)))?;
            output.extend_from_slice(&encoded);
        }
        Ok(())
    }
}

fn transaction(file: &mut File, write: impl FnOnce(&mut File) -> io::Result<()>) -> io::Result<()> {
    // Windows append-only access cannot truncate after a partial write.
    let size = file.seek(SeekFrom::End(0))?;
    if let Err(error) = write(file).and_then(|_| file.sync_data()) {
        file.set_len(size)
            .and_then(|_| file.sync_data())
            .map_err(|rollback| {
                io::Error::other(format!("{error}, rollback failed: {rollback}"))
            })?;
        return Err(error);
    }
    Ok(())
}

fn publish(path: &Path, bytes: &[u8]) -> io::Result<()> {
    let tmp = path.with_extension(format!("{}.tmp", std::process::id()));
    let mut file = File::create_new(&tmp)?;
    let written = file.write_all(bytes).and_then(|_| file.sync_all());
    drop(file);
    let wide = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
    let result = written.and_then(|_| {
        if unsafe {
            MoveFileExW(
                wide(&tmp).as_ptr(),
                wide(path).as_ptr(),
                MOVEFILE_WRITE_THROUGH,
            )
        } == 0
        {
            Err(io::Error::last_os_error())
        } else {
            Ok(())
        }
    });
    if result.is_err() {
        let _ = fs::remove_file(tmp);
    }
    result
}

#[test]
fn exclusive_publish_and_rollback() {
    let dir = std::env::temp_dir().join(format!("dsh-write-{}", std::process::id()));
    for mode in ["none", "zstd"] {
        let dir = dir.join(mode);
        let open = || V4SessionWriter::open(&dir, "id", 1, None, Some(mode));
        let (mut writer, _) = open().unwrap();
        assert_eq!(open().err().unwrap().kind(), io::ErrorKind::WouldBlock);
        let event = json!({"type":"turn/start","time":1,"seq":0,"data":{"turn":0}});
        writer.append(&[&event]).unwrap();
        let path = writer.path.clone();
        let original = fs::read(&path).unwrap();
        assert!(publish(&path, b"replace").is_err());
        let mut file = File::options().write(true).open(&path).unwrap();
        assert!(
            transaction(&mut file, |file| {
                file.write_all(b"partial")?;
                Err(io::Error::other("injected"))
            })
            .is_err()
        );
        drop(file);
        assert_eq!(fs::read(&path).unwrap(), original);
        drop(writer);
        let (mut writer, events) = open().unwrap();
        assert_eq!(events, [event]);
        writer
            .append(&[json!({"type":"step/start","seq":1})])
            .unwrap();
        assert_eq!(
            crate::read_session_tail_indexed(&path, None, 1).unwrap()["events"][0]["seq"],
            1
        );
    }
    fs::remove_dir_all(dir).unwrap();
}
