# Code Signing Policy

Free code signing for Windows releases of **Agit** is provided by [SignPath.io](https://signpath.io/), with certificates issued by the [SignPath Foundation](https://signpath.org/).

Windows binaries and installers signed under this policy list **SignPath Foundation** as the publisher.

## Team Roles

- **Authors / Committers:** Sergei Shvets (`@justserega`)
- **Reviewers:** Sergei Shvets (`@justserega`)
- **Approvers:** Sergei Shvets (`@justserega`)

Accounts with repository administration or signing approval privileges use Multi-Factor Authentication (MFA) on both GitHub and SignPath.

## Build and Signing Process

- Only official tagged releases (`v*`) built directly from this public repository on GitHub-hosted runners (`windows-latest`) are submitted for production code signing.
- Local developer builds, pull request previews, and untagged commits are never signed with the production certificate.
- Private signing keys are managed exclusively inside SignPath's Hardware Security Module (HSM); maintainers have no access to the private key material.
- Each production signing request is reviewed and approved before the signed artifacts are published to GitHub Releases.

## Privacy Policy

- **No telemetry or tracking:** Agit does not collect, store, or transmit analytics, crash reports, usage telemetry, or personal data.
- **Local-only state:** Open repository tabs, UI preferences (theme, auto-refresh toggle), and Git inspection state stay strictly on your local machine.
- **Network activity:** Agit only makes network connections for:
  1. Git operations (`fetch`, `pull`, `push`, remote branch deletion) against the Git remotes configured in your own repositories.
  2. Checking for and downloading new Agit releases from `https://github.com/justserega/agentic-git` when running an installed build.

## Security

If you discover a security vulnerability or suspect a tampered release binary, please follow the reporting instructions in [SECURITY.md](SECURITY.md).
