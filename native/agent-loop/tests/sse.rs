use dsh_agent_loop::{events::*, sse::*};
use serde_json::{Value, json};

fn start() -> Value {
    json!({"type":"message_start","message":{"usage":{"input_tokens":4,"output_tokens":1,"cache_read_input_tokens":2,"cache_creation_input_tokens":3}}})
}
fn open(block: Value) -> Value {
    json!({"type":"content_block_start","index":9,"content_block":block})
}
fn delta(value: Value) -> Value {
    json!({"type":"content_block_delta","index":9,"delta":value})
}
fn close() -> Value {
    json!({"type":"content_block_stop","index":9})
}
fn settle(reason: &str) -> Value {
    json!({"type":"message_delta","delta":{"stop_reason":reason},"usage":{"output_tokens":7}})
}
fn stop() -> Value {
    json!({"type":"message_stop"})
}
fn translate(events: Vec<Value>, chunks: &mut Vec<Chunk>) -> Result<Completion, Failure> {
    let mut translator = MessagesStreamTranslator::new("model");
    let mut parser = SseDecoder::default();
    for event in events {
        for byte in format!("data: {event}\n\n").bytes() {
            if parser.feed(&[byte], || {}, |v| translator.push(v, |c| chunks.push(c)))? {
                return translator.finish();
            }
        }
    }
    translator.finish()
}

#[test]
fn single_byte_bom_heartbeat_multiline_and_incomplete_tail() {
    for eol in ["\n", "\r", "\r\n"] {
        let wire = format!(
            "\u{feff}: pulse{eol}event: ping{eol}data: {{\"type\":{eol}data: \"ping\",\"text\":\"中文🌍\"}}{eol}{eol}data: invalid{eol}"
        );
        let mut parser = SseDecoder::default();
        let mut pulses = 0;
        let mut events = vec![];
        for b in wire.bytes() {
            parser
                .feed(
                    &[b],
                    || pulses += 1,
                    |v| {
                        events.push(v);
                        Ok(false)
                    },
                )
                .unwrap();
        }
        assert_eq!(pulses, 2);
        assert_eq!(events, [json!({"type":"ping","text":"中文🌍"})])
    }
}

#[test]
fn thinking_signature_usage_and_wire_indices() {
    let mut chunks = vec![];
    let result=translate(vec![json!({"type":"ping"}),start(),open(json!({"type":"thinking","thinking":"先","signature":"abc"})),delta(json!({"type":"thinking_delta","thinking":"思考"})),delta(json!({"type":"signature_delta","signature":"123"})),close(),
json!({"type":"content_block_start","index":2,"content_block":{"type":"text","text":"中"}}),
json!({"type":"content_block_delta","index":2,"delta":{"type":"text_delta","text":"文"}}),
json!({"type":"content_block_stop","index":2}),settle("stop_sequence"),stop()],&mut chunks).unwrap();
    assert_eq!(
        result.content,
        [
            ContentBlock::Reasoning {
                text: "先思考".into()
            },
            ContentBlock::Text {
                text: "中文".into()
            }
        ]
    );
    assert_eq!(result.replay_state["blocks"][0]["signature"], "abc123");
    assert_eq!(result.usage.total_tokens, 16);
    assert_eq!(result.reason, FinishReason::Stop);
    assert!(matches!(chunks[4], Chunk::BlockStart { index: 1, .. }));
    assert!(matches!(chunks.last(), Some(Chunk::Finish { .. })))
}

fn tool(args: &str, reason: &str) -> Vec<Value> {
    vec![
        start(),
        open(json!({"type":"tool_use","id":"c","name":"search","input":{}})),
        delta(json!({"type":"input_json_delta","partial_json":args})),
        close(),
        settle(reason),
        stop(),
    ]
}
#[test]
fn tool_arguments_are_objects_except_truncated_calls() {
    for args in ["{", "null", "[]", "1", "true", "\"abc\""] {
        let error = translate(tool(args, "tool_use"), &mut vec![]).unwrap_err();
        assert_eq!(error.code, "INVALID_TOOL_ARGUMENTS");
        assert!(error.message.contains(args))
    }
    let result = translate(tool("{", "max_tokens"), &mut vec![]).unwrap();
    assert_eq!(result.reason, FinishReason::MaxTokens);
    let mut events = tool("{\"q\":", "tool_use");
    events.insert(
        3,
        delta(json!({"type":"input_json_delta","partial_json":"1}"})),
    );
    let result = translate(events, &mut vec![]).unwrap();
    assert!(
        matches!(&result.content[0],ContentBlock::ToolCall{arguments,..} if arguments=="{\"q\":1}")
    );
}

#[test]
fn refusal_delivers_usage_before_failure() {
    let mut chunks = vec![];
    let mut refusal = settle("refusal");
    refusal["delta"]["stop_details"] = json!({"explanation":"blocked"});
    let err = translate(vec![start(), refusal, stop()], &mut chunks).unwrap_err();
    assert_eq!(err.code, "CONTENT_REFUSED");
    assert!(err.message.contains("blocked"));
    assert!(matches!(chunks.as_slice(),[Chunk::Usage{usage}] if usage.total_tokens==16))
}

fn parse(decoder: &mut SseDecoder, wire: &str) -> Result<bool, Failure> {
    decoder.feed(wire.as_bytes(), || {}, |_| Ok(false))
}

#[test]
fn line_and_joined_event_limits() {
    let mut decoder = SseDecoder::new(4, 100);
    parse(&mut decoder, "1234").unwrap();
    assert!(parse(&mut decoder, "5").is_err());
    assert!(parse(&mut SseDecoder::new(3, 100), ":🌍\n").is_ok());
    assert!(parse(&mut SseDecoder::new(2, 100), ":🌍\n").is_err());
    assert!(parse(&mut SseDecoder::new(4, 100), "12345\n").is_err());
    assert!(parse(&mut SseDecoder::new(20, 4), "data: ab\ndata: cd\n").is_err());
    assert!(parse(&mut SseDecoder::new(20, 5), "data: ab\ndata: cd\n").is_ok())
}
#[test]
fn rejects_mismatched_names_bad_json_and_non_objects() {
    for wire in [
        "event: x\ndata: {\"type\":\"y\"}\n\n",
        "data: bad\n\n",
        "data: []\n\n",
        "data: {\"type\":1}\n\n",
    ] {
        assert_eq!(
            parse(&mut SseDecoder::default(), wire).unwrap_err().code,
            "MALFORMED_RESPONSE"
        )
    }
}
#[test]
fn provider_failures_are_structured() {
    for (kind, code) in [
        ("authentication_error", "AUTH"),
        ("rate_limit_error", "RATE_LIMIT"),
        ("overloaded_error", "SERVER"),
        ("invalid_request_error", "INVALID_REQUEST"),
    ] {
        let wire = format!(
            "data: {}\n\n",
            json!({"type":"error","error":{"type":kind,"message":"detail"}})
        );
        assert_eq!(
            parse(&mut SseDecoder::default(), &wire).unwrap_err(),
            Failure::new(code, "detail")
        )
    }
}
#[test]
fn invalid_order_fields_and_block_type_are_rejected() {
    let text = open(json!({"type":"text","text":""}));
    for events in [
        vec![text.clone()],
        vec![start(), start()],
        vec![start(), close()],
        vec![start(), text.clone(), close(), close()],
        vec![start(), text.clone(), close(), text.clone()],
        vec![start(), settle("end_turn"), text.clone()],
        vec![
            start(),
            text.clone(),
            delta(json!({"type":"thinking_delta","thinking":"x"})),
        ],
        vec![start(), text.clone(), settle("end_turn"), stop()],
        vec![start(), text, close(), stop()],
        vec![
            start(),
            open(json!({"type":"tool_use","name":"","id":"c","input":{}})),
        ],
        vec![
            start(),
            open(json!({"type":"tool_use","name":"a","id":"c","input":[]})),
        ],
        vec![start(), settle("other")],
        vec![
            start(),
            json!({"type":"message_delta","delta":{},"usage":{"output_tokens":-1}}),
        ],
        vec![
            start(),
            json!({"type":"content_block_stop","index":9007199254740992u64}),
        ],
    ] {
        assert_eq!(
            translate(events, &mut vec![]).unwrap_err().code,
            "MALFORMED_RESPONSE"
        )
    }
    assert_eq!(
        translate(vec![start()], &mut vec![]).unwrap_err().code,
        "STREAM_CLOSED"
    );
    assert_eq!(
        translate(vec![start(), settle("end_turn"), stop()], &mut vec![])
            .unwrap_err()
            .code,
        "EMPTY_RESPONSE"
    )
}
