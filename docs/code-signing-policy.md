# Code signing policy

**Releases of Blackglass Trace are not code signed yet.** Signing is planned once the app has a track record to show. This page describes how releases are built today and will be updated when signing is in place.

## How releases are built

Every release file is built by GitHub Actions from the source code in this repository, using the workflow in [`.github/workflows/release.yml`](../.github/workflows/release.yml). Nothing is built on a developer's own machine and uploaded by hand. The build scripts and workflow files are part of the source code and are reviewed like any other change.

Each release lists the SHA-256 hash of every file, so a download can be checked against it.

## Team roles

| Role | Who |
| --- | --- |
| Committers and reviewers | [blackglass-software](https://github.com/blackglass-software) |
| Approvers | [blackglass-software](https://github.com/blackglass-software) |

Changes from anyone outside the team are reviewed by a team member before they are merged. Every release is approved by an approver before it is published. All team members use multi-factor authentication on GitHub.

## Privacy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

Blackglass Trace has no telemetry, no update check and no network features of its own. It reads the log files it is asked to open, which may be on a network share, and keeps its settings in a file in the user's own profile.

## Reporting a problem

If you believe a release file has been tampered with, or is behaving in a way this policy says it should not, please [open an issue](https://github.com/blackglass-software/trace/issues).
