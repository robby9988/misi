//! Contextual line diffs for file tools. Keep line endings in the comparison
//! keys so a change to the final newline still produces a hunk.

use napi_derive::napi;
use std::collections::HashMap;

#[napi(object, use_nullable = true)]
pub struct TextDiff {
    pub old_text: Option<String>,
    pub new_text: String,
}

#[derive(Clone, Copy, Default)]
struct Point {
    old: usize,
    new: usize,
}

impl Point {
    fn distance(self) -> usize {
        self.old + self.new
    }
}

#[derive(Clone, Copy, Default)]
struct Path {
    end: Point,
    middle: Point,
}

enum Overlap {
    Disjoint,
    Aligned,
    Ambiguous,
}

/// Every occurrence of a shared line must already line up before we can
/// split at equal offsets. Otherwise a repeated line may move the edit.
fn overlap(old: &[&str], new: &[&str]) -> Overlap {
    let (short, long) = if old.len() <= new.len() {
        (old, new)
    } else {
        (new, old)
    };
    let mut aligned = HashMap::with_capacity(short.len());
    for (i, &line) in short.iter().enumerate() {
        *aligned.entry(line).or_insert(true) &= line == long[i];
    }
    let mut result = Overlap::Disjoint;
    for (i, &line) in long.iter().enumerate() {
        if let Some(&all_aligned) = aligned.get(line) {
            if !all_aligned || short.len() != long.len() || short[i] != line {
                return Overlap::Ambiguous;
            }
            result = Overlap::Aligned;
        }
    }
    result
}

/// Find a point halfway along the winning Myers path. Each diagonal carries its
/// own crossing, so splitting the two subproblems needs only two live frontiers.
/// The inputs have no common prefix. None means every line changed.
fn midpoint(old: &[&str], new: &[&str]) -> Option<Point> {
    let total = old.len() + new.len();
    let half = total / 2;
    let probe_at = total.isqrt();
    let mut previous = vec![Path::default()];
    let mut next = Vec::new();

    for edits in 1..=total {
        // Delay indexing until the edit grid would cost more than a linear scan.
        if edits == probe_at {
            match overlap(old, new) {
                Overlap::Disjoint => return None,
                Overlap::Aligned => {
                    return Some(Point {
                        old: old.len() / 2,
                        new: new.len() / 2,
                    });
                }
                Overlap::Ambiguous => {}
            }
        }
        for index in 0..=previous.len() {
            let insert = previous.get(index).filter(|p| p.end.new < new.len());
            let delete = index
                .checked_sub(1)
                .map(|i| &previous[i])
                .filter(|p| p.end.old < old.len());
            // jsdiff prefers deletion on equal predecessor positions. Ties
            // determine which repeated lines appear in the context.
            let (parent, mut end) =
                if let Some(d) = delete.filter(|d| insert.is_none_or(|i| d.end.old >= i.end.old)) {
                    let mut end = d.end;
                    end.old += 1;
                    (d, end)
                } else if let Some(i) = insert {
                    let mut end = i.end;
                    end.new += 1;
                    (i, end)
                } else {
                    continue;
                };
            while end.old < old.len() && end.new < new.len() && old[end.old] == new[end.new] {
                end.old += 1;
                end.new += 1;
            }
            let middle = if parent.end.distance() < half && end.distance() >= half {
                // A matched line advances both coordinates.
                let back = (end.distance() - half) / 2;
                Point {
                    old: end.old - back,
                    new: end.new - back,
                }
            } else {
                parent.middle
            };
            if end.distance() == total {
                return Some(middle);
            }
            // At either edge, diagonals further out cannot improve the path.
            if end.new == new.len() {
                next.clear();
            }
            next.push(Path { end, middle });
            if end.old == old.len() {
                break;
            }
        }
        std::mem::swap(&mut previous, &mut next);
        next.clear();
    }
    unreachable!("deleting and inserting every line always reaches the end")
}

struct Hunk {
    start: Point,
    end: Point,
}

fn changes(
    old: &[&str],
    new: &[&str],
    mut start: Point,
    end: Point,
    context: usize,
    hunks: &mut Vec<Hunk>,
) {
    while start.old < end.old && start.new < end.new && old[start.old] == new[start.new] {
        start.old += 1;
        start.new += 1;
    }
    if start.distance() == end.distance() {
        return;
    }
    if start.old < end.old && start.new < end.new {
        if let Some(mid) = midpoint(&old[start.old..end.old], &new[start.new..end.new]) {
            let cut = Point {
                old: start.old + mid.old,
                new: start.new + mid.new,
            };
            changes(old, new, start, cut, context, hunks);
            changes(old, new, cut, end, context, hunks);
            return;
        }
    }

    let start = Point {
        old: start.old.saturating_sub(context),
        new: start.new.saturating_sub(context),
    };
    let end = Point {
        old: end.old.saturating_add(context).min(old.len()),
        new: end.new.saturating_add(context).min(new.len()),
    };
    if let Some(last) = hunks.last_mut().filter(|h| start.old <= h.end.old) {
        last.end = end;
    } else {
        hunks.push(Hunk { start, end });
    }
}

fn text(lines: &[&str]) -> String {
    let mut result = lines.concat();
    if result.ends_with('\n') {
        result.pop();
    }
    result
}

/// Emit the two contiguous texts directly, without constructing unified patch markers.
#[napi(js_name = "diffHunks", catch_unwind)]
pub fn diff_hunks(before: String, after: String, context: u32) -> Vec<TextDiff> {
    let old: Vec<_> = before.split_inclusive('\n').collect();
    let new: Vec<_> = after.split_inclusive('\n').collect();
    let end = Point {
        old: old.len(),
        new: new.len(),
    };
    let mut hunks = Vec::new();
    changes(
        &old,
        &new,
        Point::default(),
        end,
        context as usize,
        &mut hunks,
    );
    hunks
        .into_iter()
        .map(|h| {
            let prior = &old[h.start.old..h.end.old];
            TextDiff {
                old_text: (!prior.is_empty()).then(|| text(prior)),
                new_text: text(&new[h.start.new..h.end.new]),
            }
        })
        .collect()
}
