# Pull-request approval policy

## Summary

This directory contains the upstream approval scoring and publication scripts. The hosted workflows in this fork run independently of that policy.

## Table of Contents

- [Verification](#verification)
- [Dev Note](#dev-note)

## Verification

Run `pnpm run test:approval-policy` to exercise scoring, delegation, review handling and simulated publication. The tests use fixtures for upstream event payloads and API responses.

## Dev Note

The [upstream status decision](../../.agents/notes/archived/process/2026-10-20-weighted-approval-status-gate-with-check-run-label.md) explains the publisher's commit status and check run.
