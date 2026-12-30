//! Hosts own cancellation, transport, time and scheduling.
use crate::events::*;

pub trait Clock {
    fn now_ms(&self) -> u64;
    fn wait_ms(&mut self, delay: u64, cancel: &dyn CancelSignal);
}
pub trait CancelSignal {
    fn cause(&self) -> Option<CancelCause>;
}
pub type Fragments<'a> = Box<dyn Iterator<Item = Result<Vec<u8>, Failure>> + 'a>;
pub trait LlmPort {
    fn stream<'a>(
        &'a mut self,
        history: &[&Message],
        cancel: &'a dyn CancelSignal,
    ) -> Result<Fragments<'a>, Failure>;
}

#[derive(Clone, Debug)]
pub struct Call {
    pub id: String,
    pub name: String,
    pub arguments: String,
}
pub trait ToolPort {
    /// Return outcomes in call order, including NotStarted for queued cancellations.
    /// The host schedules at most parallelism active calls at once.
    fn execute(
        &mut self,
        calls: &[Call],
        parallelism: usize,
        cancel: &dyn CancelSignal,
    ) -> Vec<ToolOutcome>;
}

pub enum Frame<'a> {
    Start,
    Chunk(&'a Chunk),
    End { seq: u64 },
}
pub trait EventObserver {
    fn frame(&mut self, frame: Frame<'_>);
    fn committed(&mut self, _event: &SessionEvent) {}
}
