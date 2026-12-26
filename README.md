# TaskbarQuota Custom

An unofficial Windows x64 fork of [TaskbarQuota](https://github.com/zioder/TaskbarQuota) by Zied Kallel. See [the upstream release history](https://github.com/zioder/TaskbarQuota/releases). The custom branch tracks its own releases.

[한국어 설정 안내](docs/Remote-ko.md) · [Download](https://github.com/khsoo01/TaskbarQuota/releases/latest) · [Upstream README](README.upstream.md)

## What changed

- Separate quota and activity widgets across two monitors. Lock them to the left edge or restore drag positioning.
- Show Codex remote sessions, Claude Remote Control and Claude Desktop SSH sessions alongside local jobs. Remote rows show the session title and elapsed time.
- Prioritize Waiting, Working, Failed, Completed and Idle in that order. Use arrows or the mouse wheel to browse tasks.
- Keep Codex reset countdowns at 100% remaining when a reset timestamp is available.
- Retry temporary Claude login refresh failures and avoid focusing a hidden activity panel on updates.

## Install

Download the unsigned x64 installer or extract the entire portable ZIP and run `TaskbarQuotaCustom.exe`. SHA-256 checksums accompany release assets. Quit any other TaskbarQuota instance before launching. The unpackaged versions can share settings and credentials under `%LOCALAPPDATA%\TaskbarQuota`. Back up your settings before switching versions.

Under **Settings → Taskbar screens**, choose which display shows quota. With only one taskbar, both widgets appear there. For Claude, enable **Claude Remote Control** and keep the Claude Desktop Code sidebar grouped by status with the groups expanded.

## Data and limitations

The inherited usage providers may access local credentials and browser cookies and make network requests to their services. Remote tracking reads Codex desktop logs and databases, Claude session metadata and the Claude Desktop sidebar on this PC. It does not initiate an SSH connection. The widget may display private titles or prompt excerpts on screen. Do not share logs, local data directories or screenshots without reviewing them.

Session state is inferred and can lag if client data is stale. Identical SSH titles on the same host can be ambiguous. The update checker contacts this fork's GitHub Releases. Upstream documentation about the Microsoft Store, packages or update channels applies to the original project.

## Build and maintain

Use Windows x64, PowerShell 7.4+ and the .NET 10 SDK. Run `./tools/Publish-Custom.ps1` from the checkout. The script tests, publishes, waits for a running widget to quit and updates a sibling `TaskbarQuota-Custom` folder and ZIP. It also uses a `work` folder two levels above the checkout for staging.

Every day at 21:23 UTC (06:23 KST), GitHub Actions checks the latest stable upstream release. Run **Custom build and release** manually on custom to check immediately. The workflow keeps this README, refreshes README.upstream.md and sets version X.Y.Z.1. Only after tests and packaging succeed does it atomically push the merged custom branch, tag and fast-forwardable main, then publish the release. Unexpected conflicts, workflow edits and build failures require review. Check the open sync issue and Actions log. If publication alone fails after the push, rerun the failed release job. Close the issue after recovery. Updates are offered in the app.

Pushes to `custom` build and test the x64 packages. To release, update the four-part project version and matching assembly/file versions, then push a matching `vX.Y.Z.N` tag on the tested custom commit. The tag workflow publishes the installer, portable ZIP and checksums. When forking again, change the repository coordinates in the project and installer before distributing builds.

## License

[MIT](LICENSE). Original copyright © 2026 Zied Kallel. This fork is maintained independently.
