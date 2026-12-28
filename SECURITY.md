# Security Policy

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues.**

Report security issues privately through GitHub's built-in security advisory flow:

**[Report a vulnerability](https://github.com/bilbospocketses/control-menu/security/advisories/new)**

This opens a private channel between you and the maintainer — no public disclosure until a fix is ready.

## What to Include

When reporting, please provide:

- A clear description of the vulnerability and its impact
- Steps to reproduce (proof-of-concept code, configuration, or network conditions)
- The affected version / commit
- Any mitigations you're aware of

## Response Expectations

- **Acknowledgement:** within **72 hours** of receipt
- **Triage and initial assessment:** within one week
- **Fix and disclosure timeline:** discussed with the reporter on a per-issue basis, depending on severity and complexity

## Supported Versions

Security fixes target the latest commit on `master`. Older commits are not maintained.

## Scope

In scope: the ASP.NET Core / Blazor Server app, its SQLite store, ADB / go2rtc / ws-scrcpy-web orchestration, the Imaging Tools' invocation of the bundled image binaries (ImageMagick, vtracer, potrace), email notification delivery, and the first-run wizard flow.

> **Cross-origin framing of ws-scrcpy-web.** Control Menu frames ws-scrcpy-web from a different origin. It never edits ws-scrcpy-web's configuration: it asks (`POST /embed-request`, naming Control Menu's own origin), a human approves the prompt inside ws-scrcpy-web, and ws-scrcpy-web writes the grant to its own `frameAncestors`. ws-scrcpy-web additionally refuses every request from a host name it does not list in `allowedHosts` (a DNS-rebinding guard; `localhost` and IP literals pass). A way to obtain a framing grant without a human approving it in ws-scrcpy-web, or to make Control Menu request one for an origin it does not own, is in scope — please report it.
>
> The bundled ImageMagick is shipped with a hardened `policy.xml` (deny-by-default coders + a small format allowlist, known-CVE-historical coders denied explicitly, and resource caps) staged next to `magick.exe`. An update of ImageMagick from within Control Menu gets the same policy before it runs for the first time, and at each start Control Menu puts it back if it is missing or differs; if it cannot, the Imaging Tools do not use ImageMagick. In a folder you chose yourself (Settings > Dependencies > Install Path) Control Menu changes nothing at the start and only logs a different policy: there you decide what ImageMagick may do. If you find a way to bypass that policy or to make the Imaging Tools process attacker-controlled input unsafely, that is in scope — please report it.
>
> The camera helper, go2rtc, is set up to listen on this computer only and to answer only its pages and the picture. go2rtc older than 1.9.12 is not started. If you find a way to reach it from another computer, or to change its settings or read the camera logins through it, that is in scope — please report it. Known and not solved yet: a web page from elsewhere can still make go2rtc connect to an address of its choice, and go2rtc follows a redirect that the camera itself gives for the picture.

Out of scope:
- Vulnerabilities in upstream dependencies (ws-scrcpy-web, go2rtc, node-pty, EF Core, etc.) that have not been released against Control Menu — report those upstream.
- Issues requiring physical or console access to a host already running the app.
- Self-XSS or similar issues requiring the victim to paste attacker-controlled code into devtools.
- Anything that requires the reporter to have valid admin credentials on the host machine.

Thanks for helping keep the project safe.
