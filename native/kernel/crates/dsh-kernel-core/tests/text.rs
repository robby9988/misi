use dsh_kernel_core::{PatchHunkInput, TextDiff, apply_hunks, diff_hunks};

fn hunk(old: &str, new: &str) -> PatchHunkInput {
    PatchHunkInput {
        line_number: 7.,
        context: None,
        old_lines: vec![old.into()],
        new_lines: vec![new.into()],
        is_end_of_file: false,
    }
}

#[test]
fn pass_priority_tail_retry_and_overlap() {
    let before = "  a \na  \na\na\n";
    assert_eq!(
        apply_hunks(before, &[hunk("a", "x")]).unwrap(),
        "  a \na  \nx\na\n"
    );
    assert_eq!(
        apply_hunks(" a\na  ", &[hunk("a", "x")]).unwrap(),
        " a\nx\n"
    );
    assert_eq!(apply_hunks(" a ", &[hunk("a", "x")]).unwrap(), "x\n");
    let mut tail = hunk("a", "y");
    tail.is_end_of_file = true;
    tail.old_lines.push(String::new());
    tail.new_lines.push(String::new());
    assert_eq!(apply_hunks("a\na", &[tail]).unwrap(), "a\ny\n");
    let mut delete = hunk("b", "");
    delete.is_end_of_file = true;
    delete.new_lines.clear();
    assert_eq!(
        apply_hunks("a\nb", &[hunk("b", "x"), delete]).unwrap(),
        "a\nx\n"
    );
    let mut append = hunk("", "x");
    append.old_lines.clear();
    assert_eq!(apply_hunks("a\n\n", &[append]).unwrap(), "a\nx\n");
    let large = "‘a’\n".repeat(300);
    let edits: Vec<_> = (0..12).map(|_| hunk("'a'", "x")).collect();
    assert_eq!(
        apply_hunks(&large, &edits).unwrap(),
        "x\n".repeat(12) + &"‘a’\n".repeat(288)
    );
}

#[test]
fn touching_context_and_final_lf() {
    for (old, new) in [("a", "a\n"), ("a\n", "a")] {
        assert_eq!(
            diff_hunks(old, new, 0),
            [TextDiff {
                old_text: Some("a".into()),
                new_text: "a".into()
            }]
        );
    }
    let before = "a\nb\nc\nd\n";
    let after = "x\nb\nc\ny\n";
    assert_eq!(diff_hunks(before, after, 0).len(), 2);
    assert_eq!(
        diff_hunks(before, after, 1),
        [TextDiff {
            old_text: Some("a\nb\nc\nd".into()),
            new_text: "x\nb\nc\ny".into()
        }]
    );
}

// Independent insertion/deletion distance for small randomized Myers inputs.
fn distance(old: &[&str], new: &[&str]) -> usize {
    let mut costs: Vec<_> = (0..=new.len()).collect();
    for (i, a) in old.iter().enumerate() {
        let mut diagonal = costs[0];
        costs[0] = i + 1;
        for (j, b) in new.iter().enumerate() {
            let next = if a == b {
                diagonal
            } else {
                1 + costs[j].min(costs[j + 1])
            };
            diagonal = std::mem::replace(&mut costs[j + 1], next);
        }
    }
    costs[new.len()]
}

#[test]
fn fixed_seed_4096_patch_and_diff_cases() {
    let mut seed = 0x51de_4096_u32;
    let mut draw = |max: u32| {
        seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
        ((seed >> 8) % max) as usize
    };
    let mut lines = || {
        (0..draw(14))
            .map(|_| ["a", "b", "a", "—", "界", "🙂"][draw(6)])
            .collect::<Vec<_>>()
    };
    for i in 0..4096 {
        let old = lines();
        let new = lines();
        let before = old.join("\n");
        let after = new.join("\n");
        let lf = |s: &str| {
            if s.is_empty() {
                String::new()
            } else {
                format!("{s}\n")
            }
        };
        let diffs = diff_hunks(&lf(&before), &lf(&after), 0);
        let edits: usize = diffs
            .iter()
            .map(|h| {
                h.old_text.as_deref().unwrap_or("").lines().count() + h.new_text.lines().count()
            })
            .sum();
        assert_eq!(edits, distance(&old, &new), "case {i}: {old:?} -> {new:?}");
        let mut replace = hunk("", "");
        replace.old_lines = old.iter().map(|s| s.to_string()).collect();
        replace.new_lines = new.iter().map(|s| s.to_string()).collect();
        assert_eq!(apply_hunks(&before, &[replace]).unwrap(), lf(&after));
        match i % 4 {
            0 => assert_eq!(apply_hunks(&before, &[]).unwrap(), lf(&before)),
            1 => assert_eq!(
                apply_hunks(
                    &format!("“{before}”−x").replace('\n', " "),
                    &[hunk(&format!("\"{}\"-x", before.replace('\n', " ")), "ok")]
                )
                .unwrap(),
                "ok\n"
            ),
            _ => {
                let mut missing = hunk("missing", "x");
                missing.context = Some(if i % 4 == 2 { "anchor" } else { "absent" }.into());
                let failure = apply_hunks(&format!("anchor\n{before}"), &[missing]).unwrap_err();
                assert_eq!(failure.hunk_line_number, 7.);
                if i % 4 == 2 {
                    assert_eq!(
                        (
                            failure.stage.as_str(),
                            failure.search_start,
                            failure.pattern
                        ),
                        ("oldLines", 1., vec!["missing".into()])
                    );
                } else {
                    assert_eq!(
                        (
                            failure.stage.as_str(),
                            failure.search_start,
                            failure.pattern
                        ),
                        ("context", 0., vec!["absent".into()])
                    );
                }
            }
        }
    }
}
