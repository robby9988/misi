use dsh_kernel_core::{
    list_sessions, read_session_events_by_type_indexed as by_type, read_session_snapshot,
    read_session_tail_indexed as tail,
};
use std::{
    fs,
    path::PathBuf,
    sync::atomic::{AtomicU64, Ordering},
    time::{SystemTime, UNIX_EPOCH},
};
use zstd_safe::{CCtx, CParameter, compress_bound};

struct Fixture(PathBuf);
impl Fixture {
    fn new() -> Self {
        static NEXT: AtomicU64 = AtomicU64::new(0);
        let root = std::env::temp_dir().join(format!(
            "dsh-{}-{}-{}",
            std::process::id(),
            NEXT.fetch_add(1, Ordering::Relaxed),
            SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir(&root).unwrap();
        fs::create_dir_all(root.join("project/id")).unwrap();
        Self(root)
    }
    fn file(&self, name: &str) -> PathBuf {
        self.0.join("project/id").join(name)
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        fs::remove_dir_all(&self.0).unwrap();
    }
}

fn header(version: u32) -> String {
    format!("{{\"type\":\"session\",\"id\":\"id\",\"version\":{version},\"createdAt\":10}}\n")
}

fn frame(text: &str) -> Vec<u8> {
    let mut ctx = CCtx::create();
    ctx.set_parameter(CParameter::ChecksumFlag(true)).unwrap();
    let mut bytes = Vec::with_capacity(compress_bound(text.len()));
    ctx.compress2(&mut bytes, text.as_bytes()).unwrap();
    bytes
}

#[test]
fn chooses_highest_canonical_generation_without_fallback() {
    let dir = Fixture::new();
    for name in [
        "session.v0.jsonl",
        "session.v05.jsonl",
        "session.V5.jsonl",
        "session.v5.JSONL",
        "session.v5.jsonl.tmp",
        "session.v5.jsonl.ZSTD",
        "session.v+5.jsonl",
        "session.v5.jsonl.zstd.zstd",
    ] {
        fs::write(dir.file(name), header(5)).unwrap();
    }
    assert_eq!(list_sessions(&dir.0, 0).unwrap()["skipped"], 0);
    for version in 0..=4 {
        let name = if version == 0 {
            "session.jsonl".into()
        } else {
            format!("session.v{version}.jsonl")
        };
        fs::write(dir.file(&name), header(version)).unwrap();
        assert_eq!(
            list_sessions(&dir.0, 0).unwrap()["items"][0]["header"]["version"],
            version
        );
        fs::write(dir.file(&(name + ".zstd")), frame(&header(version))).unwrap();
        assert!(
            list_sessions(&dir.0, 0).unwrap()["items"][0]["sessionFile"]
                .as_str()
                .unwrap()
                .ends_with(".zstd")
        );
    }
    fs::write(dir.file("session.v4.jsonl.zstd"), [0]).unwrap();
    assert_eq!(list_sessions(&dir.0, 1).unwrap()["skipped"], 1);
    assert_eq!(
        list_sessions(&dir.0, 2).unwrap()["items"][0]["header"]["version"],
        4
    );
    assert_eq!(
        list_sessions(&dir.0, 0).unwrap()["items"]
            .as_array()
            .unwrap()
            .len(),
        0
    );
}

#[test]
fn reads_complete_frames_and_rejects_corrupt_tails() {
    let dir = Fixture::new();
    let path = dir.file("session.v4.jsonl.zstd");
    let first = frame(&header(4));
    let events = frame(
        "{\"type\":\"user/message\",\"data\":{\"content\":\"hi\"}}\n{\"type\":\"future\",\"at\":12}\n",
    );
    let last = frame("{\"type\":\"session/title\",\"data\":{\"title\":\"name\"}}\n");
    for cut in 1..last.len() {
        let bytes = [&first[..], &events, &last[..cut]].concat();
        fs::write(&path, &bytes).unwrap();
        let snapshot = read_session_snapshot(&path, 1).unwrap();
        assert_eq!(snapshot["tornTailTruncated"], true);
        assert_eq!(snapshot["eventCount"], 2);
        assert_eq!(snapshot["lastEventAt"], 12);
        assert_eq!(snapshot["events"].as_array().unwrap().len(), 1);
        assert_eq!(snapshot["preview"], "hi");
        assert_eq!(fs::read(&path).unwrap(), bytes);
    }
    let mut full = [first.clone(), events, last].concat();
    fs::write(&path, &full).unwrap();
    assert_eq!(read_session_snapshot(&path, 0).unwrap()["title"], "name");
    *full.last_mut().unwrap() ^= 1;
    fs::write(&path, full).unwrap();
    assert!(read_session_snapshot(&path, 1).is_err());
    assert_eq!(list_sessions(&dir.0, 1).unwrap()["skipped"], 0);
    for bad in [
        &[0][..],
        &[0x28, 0xb5, 0x2f, 0xfd, 8],
        &[0x28, 0xb5, 0x2f, 0xfd, 32, 1, 7, 0, 0],
    ] {
        fs::write(&path, [&first[..], bad].concat()).unwrap();
        assert!(read_session_snapshot(&path, 0).is_err());
    }
}

use dsh_kernel_core::{
    build_session_index, decode_zstd_frames, index::event_mask, load_valid_session_index,
};
use std::time::{Duration, Instant};

#[test]
fn frame_batch_offsets_and_limits() {
    let empty = decode_zstd_frames(&[]).unwrap();
    assert!(empty.bytes.is_empty() && empty.ends.is_empty());
    let mut bytes = [frame("界"), frame(""), frame("abc")].concat();
    let batch = decode_zstd_frames(&bytes).unwrap();
    assert_eq!(batch.bytes, "界abc".as_bytes());
    assert_eq!(batch.ends, [3, 3, 6]);
    bytes.pop();
    assert!(decode_zstd_frames(&bytes).is_none());
    assert!(decode_zstd_frames(b"broken").is_none());
    let limit = "x".repeat(1 << 20);
    assert_eq!(decode_zstd_frames(&frame(&limit)).unwrap().ends, [1 << 20]);
    assert!(decode_zstd_frames(&[frame(&limit), frame("x")].concat()).is_none());
    assert!(decode_zstd_frames(&frame(&(limit + "x"))).is_none());
}

#[test]
fn stale_bindings_corruption_and_read_only_source() {
    let dir = Fixture::new();
    let file = dir.file("session.v4.jsonl");
    let side = dir.0.join("cache/index.dshi");
    let original = header(4) + "{\"type\":\"turn/start\",\"time\":3}\npartial";
    fs::write(&file, &original).unwrap();
    assert!(build_session_index(&file, &file).is_err());
    let built = build_session_index(&file, &side).unwrap();
    assert_eq!(built.summary(), (1, Some(3)));
    assert_eq!(built.read_mask(1).unwrap().len(), 1);
    assert_eq!(fs::read_to_string(&file).unwrap(), original);
    let valid = || load_valid_session_index(&file, &side).is_some();
    let mut options = fs::File::options();
    options.read(true);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        options.share_mode(0x7);
    }
    let mut bytes = Vec::new();
    std::io::Read::read_to_end(&mut options.open(&side).unwrap(), &mut bytes).unwrap();
    assert_eq!(&bytes[..5], b"DSHI\x01");
    for length in [0, 4, 7, 8, bytes.len() - 1] {
        fs::write(&side, &bytes[..length]).unwrap();
        assert!(!valid());
    }
    let mut damaged = bytes.clone();
    damaged[90] ^= 1;
    fs::write(&side, damaged).unwrap();
    assert!(!valid());
    fs::write(&side, bytes).unwrap();
    assert!(valid());
    let modified = fs::metadata(&file).unwrap().modified().unwrap();
    let set_time = |time| {
        fs::File::options()
            .write(true)
            .open(&file)
            .unwrap()
            .set_modified(time)
            .unwrap()
    };
    set_time(modified + Duration::from_secs(3));
    assert!(!valid());
    set_time(modified);
    assert!(valid());
    fs::write(&file, original.replace("10", "11")).unwrap();
    set_time(modified);
    assert!(!valid());
    assert!(built.read_mask(1).is_err());
    fs::write(&file, original + "x").unwrap();
    set_time(modified);
    assert!(!valid());
    build_session_index(&file, &side).unwrap();
    assert!(valid());
}

#[test]
fn records_cross_frames_and_exclude_a_torn_tail() {
    let dir = Fixture::new();
    let file = dir.file("session.v4.jsonl.zstd");
    let side = dir.0.join("cache/index.dshi");
    let mut source = [
        frame(&(header(4) + "{\"type\":\"turn/")),
        frame("start\",\"time\":7}\n{\"type\":\"turn/end\",\"time\":5}\n"),
        frame("partial"),
    ]
    .concat();
    source.pop();
    fs::write(&file, &source).unwrap();
    build_session_index(&file, &side).unwrap();
    let index = load_valid_session_index(&file, &side).unwrap();
    assert_eq!(index.summary(), (2, Some(7)));
    assert_eq!(
        index.turn_boundaries().next(),
        Some((header(4).len() as u64, 1))
    );
    assert_eq!(index.read_type("turn/start").unwrap()[0]["time"], 7);
    assert_eq!(index.read_mask(3).unwrap().len(), 2);
    assert_eq!(fs::read(file).unwrap(), source);
}

#[test]
fn index_vs_full_scan_1000_turns() {
    let dir = Fixture::new();
    let file = dir.file("session.v4.jsonl.zstd");
    let side = dir.0.join("cache/index.dshi");
    let mut source = frame(&header(4));
    for turn in 1..=1000 {
        source.extend(frame(&format!("{{\"type\":\"turn/start\",\"time\":{turn}}}\n{{\"type\":\"user/message\",\"time\":{turn}}}\n{{\"type\":\"turn/end\",\"time\":{turn}}}\n")));
    }
    fs::write(&file, source).unwrap();
    let begin = Instant::now();
    build_session_index(&file, &side).unwrap();
    let build = begin.elapsed();
    let cache = dir.0.join("cache");
    assert_eq!(tail(&file, Some(&cache), 40).unwrap()["indexHit"], false);
    let mut full_times = Vec::new();
    let mut tail_times = Vec::new();
    let mut scans = Vec::new();
    let mut hits = Vec::new();
    for _ in 0..9 {
        let begin = Instant::now();
        let full = tail(&file, None, 40).unwrap();
        full_times.push(begin.elapsed());
        let begin = Instant::now();
        let mut indexed = tail(&file, Some(&cache), 40).unwrap();
        tail_times.push(begin.elapsed());
        assert_eq!(indexed["indexHit"], true);
        indexed["indexHit"] = false.into();
        assert_eq!(full, indexed);
        assert_eq!(indexed["events"][39]["time"], 1000);
        let begin = Instant::now();
        let snapshot = read_session_snapshot(&file, 1).unwrap();
        scans.push(begin.elapsed());
        let begin = Instant::now();
        let index = load_valid_session_index(&file, &side).unwrap();
        let summary = index.summary();
        hits.push(begin.elapsed());
        assert_eq!(summary, (3000, Some(1000)));
        assert_eq!(snapshot["eventCount"], summary.0);
        assert_eq!(snapshot["lastEventAt"], summary.1.unwrap());
    }
    full_times.sort_unstable();
    tail_times.sort_unstable();
    println!(
        "1000 turns / 3000 events, tail=40, 9-run medians: full {:?}, hit {:?}",
        full_times[4], tail_times[4]
    );
    scans.sort_unstable();
    hits.sort_unstable();
    let (scan, hit) = (scans[4], hits[4]);
    let index = load_valid_session_index(&file, &side).unwrap();
    assert_eq!(index.turn_boundaries().count(), 2000);
    assert_eq!(
        index.read_mask(event_mask("user/message")).unwrap().len(),
        1000
    );
    println!(
        "1000 turns / 3000 events: build {build:?}, 9-run medians: full scan {scan:?}, valid index + summary {hit:?}"
    );
}

#[test]
fn legacy_queries_and_disabled_cache_preserve_summary() {
    let dir = Fixture::new();
    let cache = dir.0.join("cache");
    for version in 0..=4 {
        let name = if version == 0 {
            "session.jsonl".to_owned()
        } else {
            format!("session.v{version}.jsonl")
        };
        let file = dir.file(&name);
        fs::write(
            &file,
            header(version) + "{\"type\":\"a\"}\n{\"type\":\"b\"}\npartial",
        )
        .unwrap();
        let cache_dir = (version < 4).then_some(cache.as_path());
        let result = tail(&file, cache_dir, 1).unwrap();
        assert_eq!(result["events"], serde_json::json!([{"type":"b"}]));
        assert_eq!(result["indexHit"], false);
        assert_eq!(result["tornTailTruncated"], true);
        assert_eq!(result["eventCount"], 2);
        assert_eq!(
            by_type(&file, cache_dir, &["a"], 0).unwrap()["events"],
            serde_json::json!([{"type":"a"}])
        );
    }
    assert!(!cache.exists());
    let blocked = dir.0.join("sessions/project/cache");
    tail(&dir.file("session.v4.jsonl"), Some(&blocked), 1).unwrap();
    assert!(!dir.0.join("sessions").exists());
}

#[test]
fn exact_names_survive_bit_collisions_and_split_records() {
    let dir = Fixture::new();
    let file = dir.file("session.v4.jsonl.zstd");
    let cache = dir.0.join("cache");
    let collision = (0..10000)
        .map(|i| format!("ext/{i}"))
        .find(|name| event_mask(name) == event_mask("ext"))
        .unwrap();
    fs::write(
        &file,
        [
            frame(&(header(4) + "{\"type\":\"session/title\",\"data\":\"name\",\"time\":7}\n")),
            frame(&format!("{{\"type\":\"{collision}\"}}\n{{\"type\":\"ex")),
            frame("t\",\"time\":5}\n{\"type\":\"ext\"}\npartial"),
        ]
        .concat(),
    )
    .unwrap();
    let summary = tail(&file, Some(&cache), 0).unwrap();
    assert_eq!(summary["events"], serde_json::json!([]));
    assert_eq!(summary["title"], "name");
    assert_eq!(summary["lastEventAt"], 5);
    assert_eq!(summary["tornTailTruncated"], true);
    let selected = by_type(&file, Some(&cache), &["ext"], 1).unwrap();
    assert_eq!(selected["indexHit"], true);
    assert_eq!(
        selected["events"],
        serde_json::json!([{"type":"ext","time":5}])
    );
    assert_eq!(
        by_type(&file, Some(&cache), &["ext"], 0).unwrap()["events"],
        tail(&file, Some(&cache), 2).unwrap()["events"]
    );
}

#[test]
fn readers_and_rebuilders_share_one_sidecar() {
    let dir = Fixture::new();
    let file = dir.file("session.v4.jsonl.zstd");
    let side = dir.0.join("cache/test.dshi");
    fs::write(&file, frame(&(header(4) + "{\"type\":\"turn/start\"}\n"))).unwrap();
    build_session_index(&file, &side).unwrap();
    std::thread::scope(|scope| {
        for i in 0..8 {
            let (file, side) = (&file, &side);
            scope.spawn(move || {
                for _ in 0..50 {
                    if i % 2 == 0 {
                        build_session_index(file, side).unwrap();
                    }
                    let index = load_valid_session_index(file, side).unwrap();
                    assert_eq!(index.read_mask(1).unwrap().len(), 1);
                }
            });
        }
    });
    assert_eq!(fs::read_dir(side.parent().unwrap()).unwrap().count(), 1);
}

#[cfg(windows)]
#[test]
fn denied_rename_preserves_previous_sidecar_and_returns_memory_result() {
    use std::os::windows::fs::OpenOptionsExt;
    let dir = Fixture::new();
    let file = dir.file("session.v4.jsonl");
    let side = dir.0.join("cache/test.dshi");
    fs::write(&file, header(4)).unwrap();
    build_session_index(&file, &side).unwrap();
    let _lock = fs::File::options()
        .write(true)
        .share_mode(3)
        .open(&side)
        .unwrap();
    fs::write(&file, header(4) + "{\"type\":\"turn/end\"}\n").unwrap();
    assert_eq!(build_session_index(&file, &side).unwrap().summary().0, 1);
    assert!(load_valid_session_index(&file, &side).is_none());
    assert_eq!(fs::read_dir(side.parent().unwrap()).unwrap().count(), 1);
}
