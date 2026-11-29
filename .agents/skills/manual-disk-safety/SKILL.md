---
name: manual-disk-safety
description: >-
  Enforces strict manual disk selection in FlashTest and forbids automated
  selection, probing, or testing against the user's real physical disks.
  Use whenever implementing, modifying, or testing disk enumeration, diagnostics,
  or partitioning in FlashTest.
---

# Manual Disk Safety & Testing Policy

## Core Rules

1. **Manual Disk Selection Only (Application Behavior)**
   - Never auto-select any physical drive on application startup or after refreshing the drive list (`SelectedDrive` must initialize to `null`).
   - Keep scan and partitioning actions disabled until the user explicitly chooses a target drive from the list.
   - Always restrict selectable targets to removable USB drives (`BusType == USB` / removable media) and exclude system, boot, and internal fixed drives.
   - Require explicit confirmation before any destructive operation (full write verification scan or partition layout modification).

2. **No Automated Hardware Disk Testing (Agent & Test Suite Policy)**
   - Never auto-select, probe, write to, or partition the user's real physical disks (`\\.\PhysicalDrive*` or drive letters) during development or automated verification.
   - All automated tests must use simulated/virtual `IBlockDevice` implementations (in-memory or temp-file-backed mocks), never real hardware drives.
   - Real USB flash drive testing is performed **manually by the user only**.

