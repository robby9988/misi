use super::*;
use dsh_agent_loop::events::CancelCause;
use std::{cell::Cell, process::Command};

struct Fixture(PathBuf);
impl Fixture {
    fn new(name: &str) -> Self {
        let base = std::env::temp_dir().join(format!(
            "dsh-tools-{name}-{}-{}",
            std::process::id(),
            crate::chat::now()
        ));
        fs::create_dir(&base).unwrap();
        fs::create_dir(base.join("Work")).unwrap();
        fs::create_dir(base.join("Work2")).unwrap();
        fs::write(base.join("Work2/outside.txt"), "PRIVATE").unwrap();
        Self(base)
    }
    fn tools(&self) -> ReadOnlyWorkspaceTools {
        ReadOnlyWorkspaceTools::new(self.0.join("Work").to_str().unwrap()).unwrap()
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        fs::remove_dir_all(&self.0).unwrap();
    }
}

struct CancelAfter(Cell<usize>);
impl CancelSignal for CancelAfter {
    fn cause(&self) -> Option<CancelCause> {
        let remaining = self.0.get();
        self.0.set(remaining.saturating_sub(1));
        (remaining == 0).then_some(CancelCause::User)
    }
}
fn call(name: &str, args: Value) -> Call {
    Call {
        name: name.into(),
        id: "id".into(),
        arguments: args.to_string(),
    }
}
fn run(port: &ReadOnlyWorkspaceTools, name: &str, args: Value) -> Result<String> {
    port.invoke(&call(name, args), &CancelAfter(Cell::new(usize::MAX)))
}

#[test]
fn rejects_windows_names_and_sibling_prefixes() {
    let fixture = Fixture::new("names");
    let port = fixture.tools();
    for path in [
        "CON",
        "prn",
        "AUX",
        "NUL.txt",
        "con.tar.gz",
        "COM1",
        "COM¹.log",
        "com²",
        "LPT³",
        "lpt9.a",
        "a.txt ",
        "a.txt.",
        "file.txt:ads",
        "a\0b",
        r"\\.\PhysicalDrive0",
        r"\\?\C:\Windows\win.ini",
        r"\\localhost\c$\a",
        r"C:relative",
        r"sub\NUL.txt\file",
        "//server/share",
        "dir/COM1/../a",
    ] {
        assert_eq!(
            port.resolve(path).unwrap_err().code,
            "INVALID_PATH",
            "{path:?}"
        );
    }
    for path in [
        "../outside.txt",
        r"sub\..\..\outside.txt",
        fixture.0.join("Work2/outside.txt").to_str().unwrap(),
    ] {
        assert_eq!(
            port.resolve(path).unwrap_err().code,
            "PATH_OUTSIDE_WORKSPACE"
        );
    }
    assert!(contained(Path::new(r"C:\Work"), Path::new(r"C:\Work2")).is_err());
    assert!(contained(Path::new(r"C:\Work"), Path::new(r"c:\work\file")).is_ok());
    assert!(contained(Path::new(r"C:\Work"), Path::new(r"D:\Work")).is_err());
    assert_eq!(port.resolve("a/../.").unwrap(), port.workspace_root);
}

#[test]
fn real_ntfs_junction_escape_is_denied_and_traversal_skips_it() {
    let fixture = Fixture::new("junction");
    let link = fixture.0.join("Work/escape");
    let status = Command::new("cmd")
        .args(["/d", "/c", "mklink", "/J", "escape", r"..\Work2"])
        .current_dir(fixture.0.join("Work"))
        .status()
        .unwrap();
    assert!(status.success());
    assert_ne!(
        fs::symlink_metadata(&link).unwrap().file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT,
        0
    );
    assert_eq!(
        fs::read_to_string(link.join("outside.txt")).unwrap(),
        "PRIVATE"
    );
    let port = fixture.tools();
    assert_eq!(
        run(&port, "read", json!({"file_path":"escape/outside.txt"}))
            .unwrap_err()
            .code,
        "PATH_OUTSIDE_WORKSPACE"
    );
    assert_eq!(run(&port, "list_dir", json!({})).unwrap(), "");
    assert_eq!(
        run(&port, "grep", json!({"pattern":"PRIVATE"})).unwrap(),
        "No matches"
    );
    fs::remove_dir(link).unwrap();
    println!("Junction: read PATH_OUTSIDE_WORKSPACE, list_dir skipped, grep no matches");
}

#[test]
fn read_pages_binary_and_utf8_limits() {
    let fixture = Fixture::new("read");
    let port = fixture.tools();
    let file = fixture.0.join("Work/data");
    let read = || run(&port, "read", json!({"file_path":"data"}));
    fs::write(&file, "one\r\ntwo\nthree").unwrap();
    assert_eq!(
        run(
            &port,
            "read",
            json!({"file_path":"data","offset":2,"limit":1})
        )
        .unwrap(),
        "2\ttwo\n[Truncated, continue with offset=3]"
    );
    assert!(read().unwrap().ends_with("[End of file, 3 lines]"));
    fs::write(&file, "one\n\0").unwrap();
    assert_eq!(read().unwrap_err().code, "BINARY_FILE");
    fs::write(&file, format!("{}\n", "中".repeat(5000)).repeat(12)).unwrap();
    let page = read().unwrap();
    assert!(page.len() <= READ_BYTES && page.contains("offset=9"));
    assert_eq!(page.lines().next().unwrap().chars().count(), 2002);
}

#[test]
fn sorted_listing_filtered_literal_search_and_cancellation() {
    let fixture = Fixture::new("grep");
    let root = fixture.0.join("Work");
    for dir in ["z", ".git", "node_modules"] {
        fs::create_dir(root.join(dir)).unwrap();
        fs::write(root.join(dir).join("a.rs"), "x\nA.b\naxb").unwrap();
    }
    fs::write(root.join("b.cs"), "a.b").unwrap();
    fs::write(root.join("a.rs"), "a.b\nA.B").unwrap();
    fs::write(root.join("bin.rs"), b"a.b\0").unwrap();
    fs::write(root.join("bad.rs"), b"a.b\xff").unwrap();
    fs::write(root.join("large.rs"), "a.b".repeat(700_000)).unwrap();
    let mut port = fixture.tools();
    assert_eq!(
        run(&port, "list_dir", json!({"max_entries":2})).unwrap(),
        "z/\na.rs\t7 bytes\n[Truncated]"
    );
    let args = json!({"pattern":"a.b","include":"*.rs","case_insensitive":true});
    assert_eq!(
        run(&port, "grep", args.clone()).unwrap(),
        "z/a.rs\nLine 2: A.b\na.rs\nLine 1: a.b\nLine 2: A.B\n"
    );
    assert_eq!(
        run(&port, "grep", json!({"pattern":"a.b","path":"a.rs"})).unwrap(),
        "a.rs\nLine 1: a.b\n"
    );
    assert!(
        run(&port, "grep", json!({"pattern":"a.b","max_results":1}))
            .unwrap()
            .ends_with("[Truncated]")
    );
    assert_eq!(
        port.execute(&[call("grep", args)], 1, &CancelAfter(Cell::new(12))),
        [ToolOutcome::NotStarted]
    );
}

#[test]
fn rejects_malformed_calls_and_limits() {
    let fixture = Fixture::new("errors");
    let mut port = fixture.tools();
    for include in ["", "!*.rs", "*.rs,*.cs", "a b"] {
        assert_eq!(
            run(&port, "grep", json!({"pattern":"x","include":include}))
                .unwrap_err()
                .code,
            "INVALID_ARGUMENTS"
        );
    }
    for (name, args) in [
        ("read", json!(["x", 1, 10])),
        ("list_dir", json!({"path":null})),
        ("read", json!({"file_path":"x","limit":2001})),
        ("read", json!({"file_path":"x","offset":0})),
        ("list_dir", json!({"max_entries":501})),
        ("grep", json!({"pattern":""})),
        ("grep", json!({"pattern":"x","max_results":201})),
    ] {
        assert_eq!(
            run(&port, name, args).unwrap_err().code,
            "INVALID_ARGUMENTS"
        );
    }
    let mut bad = call("read", json!({}));
    bad.arguments = "{".into();
    let results = port.execute(
        &[bad, call("write", json!({}))],
        1,
        &CancelAfter(Cell::new(10)),
    );
    assert!(matches!(&results[0], ToolOutcome::Failed(e) if e.code=="INVALID_ARGUMENTS"));
    assert!(matches!(&results[1], ToolOutcome::Failed(e) if e.code=="UNKNOWN_TOOL"));
}
