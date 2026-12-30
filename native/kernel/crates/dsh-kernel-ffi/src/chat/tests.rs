//! Drive the exported ABI against a real socket, including a response stalled mid-event.
use super::*;
use crate::{dsh_kernel_free_buffer, input};
use serde_json::{Value, json};
use std::{
    fs,
    io::{BufRead, BufReader, Read, Write},
    net::TcpListener,
    path::Path,
    thread,
    time::{Duration, Instant},
};

fn request_body(socket: &std::net::TcpStream) -> (String, Value) {
    socket
        .set_read_timeout(Some(Duration::from_secs(3)))
        .unwrap();
    let mut reader = BufReader::new(socket);
    let mut headers = String::new();
    while reader.read_line(&mut headers).unwrap() > 0 && !headers.ends_with("\r\n\r\n") {}
    let headers = headers.to_lowercase();
    assert!(headers.starts_with("post /local/v1/messages "));
    let len = headers
        .lines()
        .find_map(|s| s.strip_prefix("content-length: "))
        .unwrap()
        .parse()
        .unwrap();
    let mut body = vec![0; len];
    reader.read_exact(&mut body).unwrap();
    (headers, serde_json::from_slice(&body).unwrap())
}

fn start(dir: &Path, status: u32, stall: bool) -> (u64, thread::JoinHandle<Value>) {
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let url = format!(
        "http://{}/local{}",
        listener.local_addr().unwrap(),
        if stall { "/v1/" } else { "" }
    );
    let server = thread::spawn(move || {
        let (mut socket, _) = listener.accept().unwrap();
        let (headers, body) = request_body(&socket);
        for header in [
            "content-type: application/json",
            "accept: text/event-stream",
            "anthropic-version: 2023-06-01",
            "x-api-key: mock",
            "x-test: extra",
        ] {
            assert!(headers.contains(header))
        }
        write!(socket,"HTTP/1.1 {status} response\r\nConnection: close\r\nRetry-After: 1.5\r\nContent-Type: text/event-stream\r\n\r\n").unwrap();
        if status == 200 {
            for event in [
                json!({"type":"message_start","message":{"usage":{"input_tokens":4,"output_tokens":0}}}),
                json!({"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"思考","signature":"sig"}}),
                json!({"type":"content_block_stop","index":0}),
                json!({"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}),
                json!({"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"中文"}}),
            ] {
                write!(socket, "data: {event}\n\n").unwrap()
            }
            if stall {
                let mut byte = [0];
                match socket.read(&mut byte) {
                    Ok(0) => (),
                    Err(e) if e.kind() == std::io::ErrorKind::ConnectionReset => (),
                    other => panic!("expected request disconnect, got {other:?}"),
                }
            } else {
                for event in [
                    json!({"type":"content_block_stop","index":1}),
                    json!({"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":5}}),
                    json!({"type":"message_stop"}),
                ] {
                    write!(socket, "data: {event}\n\n").unwrap()
                }
            }
        }
        body
    });
    let request=json!({"sessionDir":dir,"sessionId":"id","baseUrl":url,"apiKey":"mock","model":"test","input":"消息","headers":{"x-test":"extra"}}).to_string();
    let mut handle = 0;
    let mut err = Default::default();
    assert_eq!(
        unsafe { dsh_kernel_chat_start(request.as_ptr(), request.len(), &mut handle, &mut err) },
        0
    );
    (handle, server)
}

fn poll(handle: u64, until: &str) -> Vec<Value> {
    let mut frames = vec![];
    let start = Instant::now();
    loop {
        let mut out = Default::default();
        let mut err = Default::default();
        let batch: Value = unsafe {
            assert_eq!(dsh_kernel_chat_poll(handle, 2, 500, &mut out, &mut err), 0);
            let batch = serde_json::from_slice(input(out.ptr, out.len).unwrap()).unwrap();
            dsh_kernel_free_buffer(out);
            batch
        };
        let chunk = batch["frames"].as_array().unwrap();
        assert!(chunk.len() <= 2);
        frames.extend_from_slice(chunk);
        if chunk.iter().any(|f| f["type"] == until) {
            return frames;
        }
        assert!(
            batch["done"] != true && start.elapsed() < Duration::from_secs(6),
            "waiting for {until}: {frames:?}"
        );
    }
}
fn directory(name: &str) -> std::path::PathBuf {
    std::env::temp_dir().join(format!("dsh-chat-{name}-{}", std::process::id()))
}

#[test]
fn invalid_tool_options_fail_before_spawn() {
    for extra in [
        json!({"maxSteps":0}),
        json!({"maxSteps":33}),
        json!({"systemPrompt":" "}),
        json!({"enableReadOnlyTools":true}),
        json!({"enableReadOnlyTools":true,"cwd":"."}),
        json!({"enableReadOnlyTools":true,"cwd":directory("missing")}),
        json!({"enableReadOnlyTools":true,"cwd":std::env::current_exe().unwrap()}),
    ] {
        let mut request = json!({"sessionDir":directory("invalid"),"sessionId":"id","baseUrl":"http://127.0.0.1","apiKey":"mock","model":"test","input":"test"});
        request
            .as_object_mut()
            .unwrap()
            .extend(extra.as_object().unwrap().clone());
        let bytes = serde_json::to_vec(&request).unwrap();
        let mut handle = 0;
        let mut err = Default::default();
        unsafe {
            assert_eq!(
                dsh_kernel_chat_start(bytes.as_ptr(), bytes.len(), &mut handle, &mut err),
                -1
            );
            dsh_kernel_free_buffer(err);
        }
        assert_eq!(handle, 0);
    }
}

#[test]
fn two_step_workspace_tools_round_trip_and_indexed_replay() {
    let dir = directory("tools");
    let cwd = dir.join("work");
    fs::create_dir_all(&cwd).unwrap();
    fs::write(cwd.join("example.rs"), "first\nneedle\n").unwrap();
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let url = format!("http://{}/local", listener.local_addr().unwrap());
    let server = thread::spawn(move || {
        let calls = [
            ("list_dir", json!({})),
            ("grep", json!({"pattern":"needle","include":"*.rs"})),
            ("read", json!({"file_path":"example.rs","offset":2})),
            ("read", json!({"file_path":"../outside.txt"})),
        ];
        for step in 1..=2 {
            let (mut socket, _) = listener.accept().unwrap();
            let (_, body) = request_body(&socket);
            assert_eq!(body["system"], "检查工作区");
            let names: Vec<_> = body["tools"]
                .as_array()
                .unwrap()
                .iter()
                .map(|tool| tool["name"].as_str().unwrap())
                .collect();
            assert_eq!(names, ["read", "list_dir", "grep"]);
            write!(
                socket,
                "HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: text/event-stream\r\n\r\n"
            )
            .unwrap();
            let mut send = |event: Value| write!(socket, "data: {event}\n\n").unwrap();
            send(
                json!({"type":"message_start","message":{"usage":{"input_tokens":4,"output_tokens":0}}}),
            );
            if step == 1 {
                for (index, (name, args)) in calls.iter().enumerate() {
                    send(
                        json!({"type":"content_block_start","index":index,"content_block":{"type":"tool_use","name":name,"id":format!("id-{index}"),"input":{}}}),
                    );
                    send(
                        json!({"type":"content_block_delta","index":index,"delta":{"type":"input_json_delta","partial_json":args.to_string()}}),
                    );
                    send(json!({"type":"content_block_stop","index":index}));
                }
            } else {
                let messages = &body["messages"];
                assert_eq!(messages[1]["role"], "assistant");
                assert_eq!(messages[2]["role"], "user");
                for (index, (name, args)) in calls.iter().enumerate() {
                    let id = format!("id-{index}");
                    assert_eq!(
                        messages[1]["content"][index],
                        json!({"type":"tool_use","name":name,"id":id,"input":args})
                    );
                    let result = &messages[2]["content"][index];
                    assert_eq!(result["type"], "tool_result");
                    assert_eq!(result["tool_use_id"], id);
                    assert_eq!(result["is_error"], index == 3);
                    let expected = [
                        "example.rs\t13 bytes",
                        "example.rs\nLine 2: needle",
                        "2\tneedle",
                        "outside the workspace",
                    ][index];
                    assert!(
                        result["content"][0]["text"]
                            .as_str()
                            .unwrap()
                            .contains(expected),
                        "{result}"
                    );
                }
                send(
                    json!({"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}),
                );
                send(
                    json!({"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"第二行找到目标，越界访问已拒绝。"}}),
                );
                send(json!({"type":"content_block_stop","index":0}));
            }
            let reason = if step == 1 { "tool_use" } else { "end_turn" };
            send(
                json!({"type":"message_delta","delta":{"stop_reason":reason},"usage":{"output_tokens":5}}),
            );
            send(json!({"type":"message_stop"}));
        }
    });
    let request=json!({"sessionDir":dir,"sessionId":"id","cwd":cwd,"baseUrl":url,"apiKey":"mock","model":"test","input":"检查","enableReadOnlyTools":true,"systemPrompt":"检查工作区"}).to_string();
    let mut handle = 0;
    let mut err = Default::default();
    assert_eq!(
        unsafe { dsh_kernel_chat_start(request.as_ptr(), request.len(), &mut handle, &mut err) },
        0
    );
    let frames = poll(handle, "turn-end");
    assert_eq!(dsh_kernel_chat_close(handle), 0);
    assert_eq!(
        frames.last().unwrap()["reason"]["kind"],
        "completed",
        "{frames:?}"
    );
    server.join().unwrap();
    assert_eq!(
        frames
            .iter()
            .filter(|f| f["type"] == "stream-start")
            .count(),
        2
    );
    let events: Vec<_> = frames
        .iter()
        .filter(|f| f["type"] == "event-committed")
        .map(|f| &f["event"])
        .collect();
    for (kind, n) in [
        ("tool/call", 4),
        ("tool/result", 4),
        ("step/start", 2),
        ("step/end", 2),
        ("assistant/message", 2),
    ] {
        assert_eq!(
            events.iter().filter(|e| e["type"] == kind).count(),
            n,
            "{kind}"
        );
    }
    assert!(
        events
            .iter()
            .any(|e| e["data"]["error"]["code"] == "PATH_OUTSIDE_WORKSPACE")
    );
    let file = dir.join("session.v4.jsonl.zstd");
    let cache = dir.join("cache");
    let tail = || dsh_kernel_core::read_session_tail_indexed(&file, Some(&cache), 120).unwrap();
    assert_eq!(tail()["events"], json!(events));
    let indexed = tail();
    assert_eq!(indexed["indexHit"], true);
    assert_eq!(indexed["events"], json!(events));
    assert_eq!(indexed["preview"], "第二行找到目标，越界访问已拒绝。");
    println!(
        "2 requests, 4 tool results (1 denied), {} committed Zstd events, indexHit=true",
        events.len()
    );
    fs::remove_dir_all(dir).unwrap();
}
#[test]
fn streaming_resume_and_repair() {
    let dir = directory("resume");
    let path = dir.join("session.v4.jsonl.zstd");
    for turn in 1..=2 {
        let (handle, server) = start(&dir, 200, false);
        let frames = poll(handle, "turn-end");
        assert_eq!(frames.last().unwrap()["reason"]["kind"], "completed");
        for kind in [
            "stream-start",
            "text-delta",
            "reasoning-delta",
            "event-committed",
        ] {
            assert!(frames.iter().any(|f| f["type"] == kind))
        }
        assert_eq!(dsh_kernel_chat_close(handle), 0);
        assert_eq!(dsh_kernel_chat_close(handle), INVALID_HANDLE);
        assert_eq!(dsh_kernel_chat_cancel(handle), INVALID_HANDLE);
        let body = server.join().unwrap();
        assert!(body.get("tools").is_none() && body.get("system").is_none());
        assert_eq!(body["messages"].as_array().unwrap().len(), turn * 2 - 1);
        if turn == 2 {
            assert_eq!(body["messages"][1]["content"][0]["signature"], "sig")
        }
        let snapshot = dsh_kernel_core::read_session_snapshot(&path, 0).unwrap();
        assert_eq!(snapshot["preview"], "中文");
        if turn == 1 {
            let (mut writer, events) =
                dsh_kernel_core::writer::V4SessionWriter::open(&dir, "id", 1, None, None).unwrap();
            writer.append(&[json!({"seq":events.len(),"time":snapshot["lastEventAt"],"type":"turn/start","data":{"turn":2}})]).unwrap()
        } else {
            assert!(
                snapshot["events"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .any(|e| e["data"]["reason"]["kind"] == "interrupted")
            );
        }
    }
    fs::remove_dir_all(dir).unwrap();
}

#[test]
fn cancel_pending_read() {
    let dir = directory("cancel");
    let mut max = Duration::ZERO;
    for i in 0..24 {
        let path = dir.join(i.to_string());
        let (handle, server) = start(&path, 200, true);
        poll(handle, "text-delta");
        let before = Instant::now();
        assert_eq!(
            thread::spawn(move || dsh_kernel_chat_cancel(handle))
                .join()
                .unwrap(),
            0
        );
        let frames = poll(handle, "turn-end");
        assert_eq!(frames.last().unwrap()["reason"]["kind"], "aborted");
        assert_eq!(dsh_kernel_chat_close(handle), 0);
        max = max.max(before.elapsed());
        assert!(max < Duration::from_millis(200), "{max:?}");
        server.join().unwrap();
        let _lock = dsh_kernel_core::writer::SessionWriteLock::acquire(&path).unwrap();
    }
    println!("24 cancellations through close, max {max:?}");
    fs::remove_dir_all(dir).unwrap();
}
#[test]
fn http_status_and_retry_after() {
    let dir = directory("errors");
    for (status, code) in [
        (401, "AUTH"),
        (403, "AUTH"),
        (402, "QUOTA"),
        (429, "RATE_LIMIT"),
        (400, "INVALID_REQUEST"),
        (413, "INVALID_REQUEST"),
        (503, "SERVER"),
    ] {
        let (handle, server) = start(&dir, status, false);
        let frames = poll(handle, "turn-end");
        let error = frames.iter().find(|f| f["type"] == "error").unwrap();
        assert_eq!(error["code"], code);
        assert_eq!(error["status"], status);
        assert_eq!(error["providerRetryAfterMs"], 1500.0);
        assert_eq!(dsh_kernel_chat_close(handle), 0);
        server.join().unwrap();
    }
    fs::remove_dir_all(dir).unwrap();
}
