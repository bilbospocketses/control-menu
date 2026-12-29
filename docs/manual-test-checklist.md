# Control Menu — Manual Test Checklist

Post-audit verification. Run the app with `dotnet run` from `src/ControlMenu/`.

---

## 1. Startup & Home Page

- [ ] App starts without errors in console
- [ ] Home page shows the icon, the title "Control Menu" and the line "Manage your Android devices, media server, and utilities from one place."
- [ ] Below it one card for each module that has pages (Android Devices, Android Power Tools, Jellyfin, Utilities, Cameras, Imaging Tools), and a Settings card at the end. Cameras has a card only if a camera is enabled
- [ ] Each link in a card opens its page; the Settings card has General, Jellyfin, Android Devices, Cameras and Dependencies
- [ ] "No modules loaded" message does NOT show (verifies module discovery works)
- [ ] Setup-wizard guard: if `setup-completed` setting is cleared, Home shows only the setup wizard (no cards)

## 2. Theme & Layout

- [ ] Dark mode is the default
- [ ] Toggle to light mode — all text is readable, no white-on-white
- [ ] Toggle back to dark — no elements stuck in light colors
- [ ] Theme persists after page refresh (stored in localStorage)
- [ ] Sidebar pill buttons are styled, not plain blue links
- [ ] Emoji icons show in sidebar (not Bootstrap Icons)
- [ ] **Page title in TopBar updates** when navigating to different pages (not stuck on "Home")

## 3. Sidebar Persistence & Navigation

- [ ] First visit: all module groups expanded by default
- [ ] Collapse a module group, refresh page — group stays collapsed
- [ ] Expand/Collapse All button visible when sidebar is expanded
- [ ] Click "Collapse all" — all groups collapse, button changes to "Expand all"
- [ ] Click "Expand all" — all groups expand
- [ ] Expand/collapse state persists across page refresh (check `sidebar-expanded-groups` in localStorage)
- [ ] Collapsed sidebar (pill mode): expand/collapse all button is hidden
- [ ] App icon visible in sidebar header when expanded
- [ ] "Control Menu" title in sidebar is a clickable link to home
- [ ] **Settings stays pinned to the bottom of the sidebar** whatever the window height — it never sits below the fold
- [ ] With every group expanded and a short window (nav list taller than the viewport): the nav list scrolls **as its own region** between the pinned header and the pinned Settings link; the page itself does not grow a scrollbar and the sidebar does not scroll away with the content
- [ ] Main content scrolls independently of the sidebar (scroll a long page — the sidebar stays put)
- [ ] Collapsed 56 px rail: a group's fly-out renders past the rail's edge, unclipped, and its items are clickable (hit-test a link at the far right of the fly-out)

## 4. Settings > General

- [ ] Theme toggle works from settings
- [ ] SMTP server field: type a value, tab out — "Saved." appears, **value stays** (does not revert)
- [ ] SMTP port field: same test — value persists after save
- [ ] SMTP username: same test
- [ ] SMTP password: type a value, tab out — "Saved." appears
- [ ] SMTP password: clear the field, tab out — "Password cleared." appears
- [ ] Notification email: type and save, value persists
- [ ] "Send Test Email" button — shows result (success or failure message)
- [ ] "Re-run Setup Wizard" button — navigates to wizard

## 5. Settings > Devices

### 5a. Registered Devices table

- [ ] Existing devices appear in the table with Status dot, Name, Type, MAC, IP, ADB Port, Last Seen
- [ ] Status dot is green for devices seen in the last 10 minutes, yellow 10m–24h, grey >24h or never
- [ ] Click "Add Device" — form appears
- [ ] Fill form (Name / Type / ADB Port / MAC), click Save — device appears in table
- [ ] Device Type dropdown offers four options: GoogleTV, AndroidPhone, AndroidTablet, AndroidWatch
- [ ] Saving with `AndroidTablet` or `AndroidWatch` persists and shows the enum value in the Type column after reload
- [ ] Click "Edit" on a device — form populates with the current device data (including PIN for phones)
- [ ] **Edit a field, click Cancel** — original value is unchanged in the table (not mutated)
- [ ] Edit a field, click Save — change is persisted
- [ ] Delete a device — confirmation dialog appears, accepting removes the device from the table
- [ ] After deleting, the device's user-assigned name is stashed at `device-name-<mac>` in the Settings table (re-appears when re-added from Scan — verify in 5c below)
- [ ] For `AndroidPhone` type: "Screen Lock PIN" field appears in the form (password input, stored encrypted via Data Protection)

### 5b. Scan Network — existing devices

- [ ] Click "Scan Network" — button disables and changes to "Scanning..." while the scan runs
- [ ] Toast message on success reports `N of M registered device(s) found` and (when applicable) `K ADB port(s) updated from mDNS` + `X new device(s) on network`
- [ ] Registered devices' Last Seen timestamp refreshes to "Just now" for anything reachable
- [ ] If a registered device's ADB port has drifted since it was added (common on Android 11+ phones that rotate wireless-debugging ports), the scan updates the ADB Port column silently — no prompt needed
- [ ] Devices not advertising via mDNS are still IP-refreshed via ARP fallback (no port update for these, since ARP doesn't know the ADB port)

### 5c. Discovered on Network panel

- [ ] After a successful Scan Network, a "Discovered on Network" section appears **only if** mDNS found devices not already in the Registered Devices table
- [ ] Registered devices do NOT appear in this panel (they're silently refreshed in 5b instead)
- [ ] Each discovered row shows: Service label (e.g. `adb-49241HFAG07SUG`), IP, ADB Port, MAC, and an "Add" button
- [ ] MAC column shows `—` when the host's ARP table hasn't resolved the IP yet; the Add button is disabled for those rows
- [ ] Click Add on an unregistered discovered device:
  - [ ] Device form opens with MAC, ADB Port, and IP pre-filled from the scan
  - [ ] Name field is blank (fresh discovery) or populated with the previously-assigned name (if this MAC was deleted before — pulled from the `device-name-<mac>` setting)
  - [ ] Within ~1–2 seconds, the Type dropdown auto-refines from `AndroidPhone` default to the correct kind based on an ADB probe (watch → AndroidWatch, TV → GoogleTV, tablet → AndroidTablet, otherwise AndroidPhone)
  - [ ] Within the same probe, Name auto-fills from `ro.product.model` when it was blank (e.g., "Pixel 9", "Galaxy Tab A"). If Name was already remembered from a previous delete, the probe does NOT overwrite it.
- [ ] Save the pre-filled device — it moves up into the Registered Devices table AND disappears from the Discovered panel (no double-offering)
- [ ] Re-run Scan Network — the now-registered device is absent from Discovered (still registered, IP/port refreshed silently)

### 5d. Delete → rediscover flow

- [ ] Register a phone, give it a memorable name (e.g., "My Phone"), save
- [ ] Delete it
- [ ] Click Scan Network — the phone appears in the Discovered panel
- [ ] Click Add — the form opens with Name already populated with "My Phone" (restored from Settings)
- [ ] Save — device is re-added with its original name intact

### 5e. A1+A4 dynamic nav and dashboards

**Empty-inventory start:**
- [ ] Fresh install or all devices deleted. Sidebar shows only "Device List" under Android Devices.
- [ ] Navigate to `/android/phone` directly in the URL bar → redirected to `/android/devices`.

**First-device emergence:**
- [ ] On Device List page, scan and add an Android Phone. Sidebar updates within one render cycle to show "Android Phone" entry.
- [ ] Click the Android Phone entry → `/android/phone` loads the newly added device.

**Multi-type sidebar:**
- [ ] Add an Android Tablet. Both "Android Phone" and "Android Tablet" entries present in sidebar.
- [ ] Add a Google TV device. "Google TV" entry present too.

**Last-device deletion while on its dashboard:**
- [ ] Navigate to `/android/tablet`. Delete the only tablet from another browser tab or via the scanner. Current tab auto-redirects to `/android/devices`.
- [ ] Repeat for phone (`/android/phone`) and Google TV (`/android/googletv`).

**Watch dashboard cold load (no hardware test possible):**
- [ ] Register a watch device (manually via DB or via scanner if the device advertises as a watch). Navigate to `/android/watch`. Page renders with "Unlock Watch" label. `ScrcpyMirror` iframe is wired.

**Wizard flow (from fresh install):**
- [ ] Walk the setup wizard. On Devices step, `DiscoveredPanel` renders, Scan Network button works, discovered list populates.
- [ ] Use inline add on a discovered row → device appears in the "Registered devices" table below.
- [ ] Complete wizard → `/` → sidebar shows the added device types.
- [ ] Visual: verify the DiscoveredPanel table doesn't horizontally overflow the wizard content area (flagged in T14 review — `data-table-fixed` column widths total ~1105px).

**Collapsed sidebar:**
- [ ] Toggle sidebar collapsed. Device type entries still render as SVG icons (no text).
- [ ] Click the Android Phone SVG icon → navigates correctly to `/android/phone`.

**Icon visual check in both themes:**
- [ ] Verify custom SVG icons render correctly in light mode.
- [ ] Verify custom SVG icons render correctly in dark mode.
- [ ] Flag any contrast issues with the device-list icon (lighter content against dark sidebar).

## 6. Settings > Cameras

### 6a. Configured cameras table

- [ ] Page loads at `/settings/cameras` with Configured cameras table (empty on first-run after legacy purge)
- [ ] Click "Add Camera" — camera form appears
- [ ] Fill form (Name, IP, Port, Username, Password), click Save — camera appears in table
- [ ] Reload page — saved camera appears in table
- [ ] Configured camera shows in sidebar with custom name (e.g., "Front Door")
- [ ] Click "✎" (Edit) on a camera — edit modal opens with current data pre-filled
- [ ] Edit a field, click Cancel — original value unchanged in table
- [ ] Edit a field, click Save — change persists in table
- [ ] Toggle the Enabled checkbox off on a camera — camera disappears from live-view (within seconds)
- [ ] Toggle back on — camera reappears in live-view
- [ ] Delete a camera — confirmation dialog appears, accepting removes it from table
- [ ] After deletion, verify no orphan secret rows in database

#### Camera scanner

- [ ] Open Settings → Cameras. Configured-cameras table shows current cameras (or empty if first-run after legacy purge).
- [ ] Click "Scan Network". Subnet modal opens; auto-detected subnet is pre-filled.
- [ ] Run scan against `192.168.1.0/24` (or whatever your LAN is). Verify Hikvision/LTS cameras appear in the Discovered panel within ~5 seconds with manufacturer + model populated.
- [ ] In a discovered ONVIF row, type a known-good username + password and click Add. Camera moves to the Configured table. Open Cameras live-view: stream plays.
- [ ] Repeat with a wrong password. Inline error "Authentication failed at HH:MM:SS" appears, row stays in panel.
- [ ] Manually configure a non-ONVIF RTSP camera (or temporarily disable ONVIF on a test camera). Discovered panel shows it as "RTSP only". Click "Add manually...". Modal appears with IP pre-filled. Enter name, manufacturer, creds, stream path. Submit; camera saves and streams.
- [ ] In the Configured table, click ✎ on a camera. Edit modal opens. Rename + save; verify the new name appears in the table AND in the left-nav sidebar entry within seconds (no manual refresh).
- [ ] Toggle the Enabled checkbox off on a camera. Verify the camera's left-nav sidebar entry disappears within seconds (go2rtc regenerates config; sidebar subscribes to ICameraChangeNotifier).
- [ ] Toggle Enabled back on. Verify the sidebar entry reappears within seconds.
- [ ] Open Control Menu in a second browser tab. Add/delete/enable-toggle/rename a camera in tab #1; verify tab #2's sidebar updates without requiring its own refresh (cross-circuit notifier propagation).
- [ ] Delete a camera. Verify it's gone from the table; no orphan secret rows in the DB.
- [ ] Set `cameras-liveness-interval-seconds` to `300` (minimum); wait for a liveness tick; verify enabled cameras' Status/Last Seen refresh. Set to `0`; verify liveness probing stops. (The old periodic subnet auto-scan was replaced by per-camera liveness in v1.0.0 — there is no longer an automatic Discovered-panel scan.)
- [ ] Add a subnet via the AddSubnetModal; verify next scan covers it.
- [ ] Close the camera scan modal while a scan is running. Verify the modal closes, the scan continues in the background, and partial Hits accumulate as discovered.

## 7. Settings > Jellyfin

- [ ] Compose file path + Parse button works (if docker-compose.yml exists)
- [ ] Container name and DB path auto-populate from compose parse, also when a comment follows the `container_name`
- [ ] A compose path that does not exist shows an error, and after a reload the old path is back
- [ ] Adding a slash to the end of the Backups or Logs path moves nothing and shows no error
- [ ] API key field: set value, tab out — saved
- [ ] API key field: clear value, tab out — "API key cleared." message
- [ ] Base URL, User ID, Cast/Crew email — save and persist correctly
- [ ] Backup retention setting saves; 0, a negative number and 366 are refused with "Backup retention must be between 1 and 365 days. It was not saved."
- [ ] Managed directories section shows stats (if dirs exist)
- [ ] The Backups stat counts card backups too: with a `media-cards/` folder under the backup directory, the file count and size include its files, not only the database backups
- [ ] Backups path migration moves `media-cards/` along with the database backups, and leaves any other `.db` file behind: change the path to a new empty dir → both arrive, and **Jellyfin > Media Cards > Restore** still finds the previous card afterwards

## 8. Settings > Dependencies

- [ ] Dependencies table loads with status badges
- [ ] **Status badges are styled** (colored pills, not plain text)
- [ ] "Check All" button runs checks, badges update
- [ ] If an update is available: "Update" button appears
- [ ] **Update dialog** has proper overlay + centered layout (not unstyled)
- [ ] **Disabled buttons** appear visually dimmed (not identical to enabled)
- [ ] **potrace** (pinned DirectUrl, no version-check URL) reads Installed `1.16` / Latest `1.16` after **Check**. A stale Latest such as `1.16.` corrects itself on a single Check — the column is derived from the download URL on every check, not remembered
- [ ] **ImageMagick** 7.1.2-25: a newer 7.1.x-y is offered after **Check**. After the update `dependencies\magick\policy.xml` is Control Menu's (it denies all formats and then names the allowed ones), and the Format Converter works
- [ ] Replace that `policy.xml` by another text and restart Control Menu: it is Control Menu's again
- [ ] Close Control Menu, delete `dependencies\platform-tools\adb.exe` and start it: the file is there again and adb shows its version
- [ ] ImageMagick in a folder of your own (Install Path) that has a `policy.xml.old`: that file is still there after an update
- [ ] **Update All** with go2rtc or vtracer among the updates: the message names them, and they can then be updated one by one
- [ ] Update adb to a version newer than 37.0.0: no warning that it could not be verified
- [ ] Update adb while another program holds `AdbWinApi.dll` in its folder: the update fails with a message, and the old adb still works

## 9. Setup Wizard (re-run from Settings > General)

- [ ] Step 1 (Welcome) loads
- [ ] Step 2 (Devices): Add a device, advance to Step 3, **click Back** — device still visible in table
- [ ] Step 3 (Cameras): "Scan Network" auto-detects the LAN subnet and runs an ONVIF-only scan; discovered cameras stream into the DiscoveredCamerasPanel
- [ ] Step 3: inline-Add a discovered camera (optional shared credentials above the grid) — it moves into the registered-cameras summary table
- [ ] Step 3: click Back to Step 2, then forward — added cameras persist
- [ ] Step 4 (Jellyfin): settings show as configured
- [ ] Step 4: with a backup retention of 0 or 366, **Next** stays on the step and says why. The same with a compose path that does not exist
- [ ] Step 5 (Email): SMTP fields and notification email
- [ ] Steps 4 and 5: change a field, click **Skip**, go back — the old value is there. The same with **Next** — the new value is there
- [ ] Step 6 (Dependencies): scan runs, found items show green "Found" badges
- [ ] Step 6: For any "Not Found" item — click "Enter Path...", enter a valid path, click OK — validates and shows version
- [ ] Step 7 (Done) — shows summary, "Finish" completes wizard

## 10. Android > Google TV Dashboard

- [ ] Page loads without errors
- [ ] If device connected: controls appear, power status dot is colored
- [ ] Screensaver shows actual state (not always "Google" — may show "Unknown" if disconnected)
- [ ] Status messages appear and auto-dismiss after 5 seconds
- [ ] Screen mirror iframe loads (if ws-scrcpy-web is configured)
- [ ] ws-scrcpy-web toolbar inside the iframe defaults to **D-pad mode** (TV DeviceKind hint is being passed correctly)
- [ ] **Mouse clicks in mirror control the TV** (left-click = tap, right-click = back, middle = home)
- [ ] **Clicks continue working after quality protection stream refresh** (no dead clicks)
- [ ] Navigate away and back — no console errors about disposed components

## 11. Android > Android Phone Dashboard

- [ ] Page loads
- [ ] "Reset ADB Port" uses the device's configured port (check the status message)
- [ ] Connect/disconnect works
- [ ] Screen mirror loads in portrait orientation
- [ ] Mirror panel sizes dynamically from actual device screen dimensions (no black bars)
- [ ] ws-scrcpy-web toolbar inside the iframe defaults to **Touch mode** (phone DeviceKind hint is being passed correctly)
- [ ] **Phone Unlock:** If PIN configured, "Unlock" button sends PIN via ADB
- [ ] **Phone Unlock:** If no PIN, shows "Set PIN in Settings" link

> USB Setup Wizard was removed in favor of mDNS device discovery. Phones and tablets are expected to be pre-configured for wireless debugging; see Settings > Devices > Scan Network.

## 11b. Android Power Tools (iframe of ws-scrcpy-web home page)

- [ ] Sidebar shows an "Android Power Tools" group between Android Devices and Jellyfin
- [ ] Clicking "Power Tools" navigates to `/android-power-tools`
- [ ] Breadcrumb in TopBar reads **"Android Power Tools"** (not "Android Devices" — page-title switch has a specific case above the `android` fallback)
- [ ] Full ws-scrcpy-web home page loads inside an iframe: device cards, Available Network Devices / Scan Network / Manually Add Device panel, Dependencies panel
- [ ] Iframe fills the content area below TopBar without introducing its own scrollbar (body scroll is locked, page-level scroll lives inside the iframe only when content actually overflows)
- [ ] If ws-scrcpy-web is not reachable: the readiness check on page init suppresses the iframe and shows a warning alert ("ws-scrcpy-web isn't reachable at <url>") with a Re-check button. Clicking Re-check re-runs it. One `GET` decides both reachability and framing (`CheckEmbedAsync`) — a refused frame lands on the separate "won't allow this page to embed it" panel instead, never on this one.
- [ ] **Refused embed → request flow.** With ws-scrcpy-web running but this origin not yet in its `frameAncestors` (fresh install, or revoke it in ws-scrcpy-web's settings): the page shows "ws-scrcpy-web is running, but won't allow this page to embed it." with the reason (the `X-Frame-Options` value or the `frame-ancestors` list it *does* allow), a **Request permission** button and **Re-check** — and no iframe element at all, not a blank frame
- [ ] Click **Request permission** → "Waiting for approval in ws-scrcpy-web." names this page's origin, says it checks every 3 seconds, shows `Time remaining` starting at 5:00 and a **Stop waiting** button. A prompt appears in the ws-scrcpy-web window within ~5 s (that is its own poll interval)
- [ ] Approve in ws-scrcpy-web → within 3 s the panel is replaced by the working iframe, with no reload
- [ ] Deny in ws-scrcpy-web → "The request was denied in ws-scrcpy-web. Nothing was changed." with **Request again**; a second request raises a fresh prompt
- [ ] Let it expire → "Timed out after 5 minutes — nobody answered in ws-scrcpy-web." (the wait ends when ws-scrcpy-web reports the request expired, or at the original deadline)
- [ ] **Stop waiting** → back to the refused panel, and the prompt in ws-scrcpy-web closes (the request is withdrawn, so approving it later grants nothing)
- [ ] Navigate away mid-wait and come back → the wait resumes with the **original** countdown, not a fresh 5:00; a decision made while away (approve or deny) is reflected on return
- [ ] Against an older ws-scrcpy-web (before v0.1.30-beta.83) or one on another machine: **Request permission** lands on "ws-scrcpy-web wouldn't accept the request." with the `"frameAncestors": [...]` fragment to add by hand and the `allowedHosts` note
- [ ] While **Waiting for approval**, the `Time remaining` clock counts down once per second — not in 3-second steps at the poll interval — and keeps pace with the countdown in ws-scrcpy-web's own prompt
- [ ] Clicking `shell` on a device card opens the xterm modal inside the iframe; terminal is interactive (typing reaches the device, output renders)
- [ ] Clicking `list files` opens the file browser modal inside the iframe; sticky header stays pinned on scroll; hover icons scale with the size picker
- [ ] Clicking `config stream` opens ConfigureScrcpy; codec / encoder dropdowns filter correctly; Connect opens ConnectModal and the stream plays inside the iframe
- [ ] All modals' backdrops cover only the iframe viewport (not Control Menu's TopBar / sidebar — they remain usable)
- [ ] ws-scrcpy-web's theme syncs bidirectionally with Control Menu via the iframe theme bridge. Toggle CM's theme — iframe content + ws-scrcpy-web's own toggle icon flip in sync. Toggle inside the iframe — CM's TopBar theme icon flips too. Reload either side — both adopt CM's persisted theme.

## 12. Cameras > Camera View (post-scanner architecture)

- [ ] Configured cameras live in the `Cameras` DB table; each gets a sidebar nav entry with the user-assigned name and the bespoke 3D-style camera SVG icon.
- [ ] Navigate to `/cameras/{guid}` for a registered camera — page renders the go2rtc-proxied stream inside an iframe.
- [ ] Navigate to a deleted camera's URL — "Camera not found" message with a link back to Settings → Cameras.
- [ ] Add a camera via Settings → Cameras → Add Camera Manually (IP and Port fields editable; full RTSP path entry).
- [ ] Add a camera via the toolbar Quick Scan / Scan Network → discovered ONVIF row → inline credentials → Add. Camera moves from Discovered into Configured.
- [ ] Add a camera via the Setup Wizard's Cameras step — registers correctly and shows in the wizard's summary table at the bottom.
- [ ] In all three add paths, the new camera's sidebar entry appears within seconds without manual refresh (cross-circuit if multiple tabs are open).
- [ ] Edit a camera's name → sidebar label updates within seconds.
- [ ] Toggle Enabled off → sidebar entry disappears; toggle back on → entry reappears.
- [ ] Delete a camera → sidebar entry disappears; go2rtc.yaml drops the stream; navigating to the old URL shows "Camera not found".
- [ ] If go2rtc is not running — Camera View page shows "Streaming service unavailable" with the reason and what to do.

## 13. Cameras > go2rtc Service

- [ ] On app startup, go2rtc process starts (port 1984 in use)
- [ ] Only cameras with credentials appear in go2rtc.yaml
- [ ] Saving camera settings triggers go2rtc restart
- [ ] If go2rtc crashes — auto-restarts (up to 2 times in 30 seconds)
- [ ] If go2rtc crashes 3 times in 30s — gives up (check logs)
- [ ] From a second computer: ports 1984, 8554 and 8555 of this computer do not answer; the camera picture on this computer still comes
- [ ] `http://127.0.0.1:1984/api/config` and `/api/streams` on this computer give 404
- [ ] Run the new MSI over an installed 1.3.1 with its go2rtc 1.9.9, once with that go2rtc still running: after the first start Settings > Dependencies shows the bundled version and the picture comes
- [ ] go2rtc 1.9.9 in a folder of your own (Install Path): it is not started or changed, and the camera page says to reset the install path; after that and a restart the picture comes
- [ ] Another program on port 1984 when Control Menu starts: that program keeps running, and the camera page names port 1984
- [ ] Change a camera's password (at the camera and in Settings > Cameras): the picture comes back at once, without a restart

## 14. Jellyfin > DB Date Update

- [ ] Page loads, shows steps overview
- [ ] Click "Start Update":
  - [ ] Step 1: Prerequisites checked — "Database, sqlite3 and backup folder are ready."
  - [ ] Point `jellyfin-db-path` at a missing file and run: Step 1 fails with "Jellyfin was not stopped; nothing was changed.", the error names the missing database, the **container keeps running**, and the Start button is back. Same with sqlite3 uninstalled: the error reads "sqlite3 is not installed (Settings → Dependencies)."
  - [ ] Step 2: Container stops (shows truncated container ID)
  - [ ] Step 3: Backup created — one `jellyfin_<stamp>.db` in the backup folder, with **no** `-wal` or `-shm` beside it
  - [ ] Step 4: SQL update runs, touching only episodes and movies (`Type IN (…TV.Episode, …Movies.Movie)`), never Person, Series, Season or BoxSet rows. If the backup fails, this step reads "Skipped: no backup was taken, so the database was not modified" and the container is still started again (the preflight makes this hard to reach by hand; `DatabaseUpdatePageTests` pins it)
  - [ ] Step 5: Container starts, then **waits for Jellyfin to be ready** — the container healthcheck reporting `healthy`, or `Startup complete` in logs timestamped *after* this start. Budget 120s. A failure here means "started but never reported ready", which is NOT `docker start` failing — the step text distinguishes the two
  - [ ] Step 6: Old database backups cleaned (older than the retention window, never the newest one, and never a `.db` file the app did not make), and card backups under `media-cards/` pruned to the newest three per library. Both the steps overview and the step-6 detail name the **configured** retention (Settings > Jellyfin), not a hard-coded 5 — change the setting to 9 and reload: "older than 9 days"
  - [ ] All steps show green checkmarks on success
- [ ] If any step fails: error shows immediately (red X), **container is restarted** on failure. If that fails too, the page says "Jellyfin is NOT running" and how to start it
- [ ] Reload the page during an update and click Start: "An update is already running", and nothing else happens
- [ ] Close the app during an update and open it again: the page says that the last update did not finish and Jellyfin may still be stopped
- [ ] Put a second Jellyfin service with a `/config` volume into the compose file and start: an error names both, and no container is stopped
- [ ] Recent Operations table shows styled status badges

## 14b. Jellyfin > Media Cards

This feature **deletes library artwork** and asks Jellyfin to rebuild it, and a library refresh drags a full recursive walk of that library behind it (~10 minutes on a real library, serially queued). Test against a disposable Jellyfin, one small library at a time. Backups are taken first, but do not run this against a library whose cards were set by hand unless you want them replaced.

- [ ] Page loads the whole My Media row from `/UserViews`: every library **and** the generated views — **Playlists** must be present (`/Library/VirtualFolders` omits it, which is why the page does not use that endpoint). Columns: Library, Type, Current card (Present / Missing / Hand-set), Previous card (Restore or —)
- [ ] **Live TV** is listed with its checkbox disabled, a **Hand-set** badge, and the reason under the name: "Jellyfin never generates a Live TV card. Deleting this one would leave the tile blank…". Any other non-generatable view shows its own reason the same way
- [ ] Nothing is ticked on load; the button reads **Select a library** and is disabled. The header checkbox ticks every regenerable row (never a disabled one); the button then reads **Regenerate N cards** (singular for one)
- [ ] Start with one small library ticked: the job panel appears with a status badge, progress bar, the message "Regenerating <name> (1 of 1)" and a **Cancel** button. The operation log (Jellyfin log directory, operation `media-card-refresh`) shows, in order: `Backing up the <name> card` → `backed up to <backups>/media-cards/<name>-yyyyMMdd-HHmmss.png` → the card is deleted and the refresh requested → `new card generated`
- [ ] Within seconds the tile on Jellyfin's home screen shows a **new** collage (different from the backed-up file) with the library name baked in — Jellyfin generated it, not Control Menu
- [ ] While waiting, the progress message reads "Waiting for Jellyfin to rebuild <name> — Ns (queued behind its library scan)" and updates about every 15 s. The cap is 20 minutes, not 3 — a library queued behind another's walk must not be reported as failed while it has not been processed
- [ ] Tick **two** libraries: the second's card is rebuilt only after the first library's walk finishes (its tile stays blank meanwhile); both end up Present; result "2 regenerated, 0 failed, out of 2 selected"
- [ ] **Cancel mid-wait** (during the second library's wait): the cancellation takes effect on the next 3-second poll — not only between libraries — the job ends as **Failed** with "Canceled after N of M libraries…", the library being waited on gets its backup **restored** (never left blank), and no further library is backed up or deleted
- [ ] **Backup fails** (e.g. make the backup directory read-only): the library is **skipped with its card untouched** — log `Backup failed, card left untouched` — rather than deleted with no way back
- [ ] **Regeneration fails** (refresh request errors, or no card inside the cap): the previous card is put back via the API — log `… — previous card restored`, result "Completed with failures (1 rolled back to the previous card)" — and the tile is never blank afterwards. Restoring goes through `POST /Items/{id}/Images/Primary` (base64 body), not a file copy
- [ ] **Restore** button: for a library with a backup, the Previous card column shows **Restore** ("Restoring…" while it runs). Click → "Restored the previous <name> card. The card it replaced was backed up; Restore again to bring it back." and the Jellyfin tile shows the old collage again. Click it once more → the first card is back
- [ ] **Restore** with two libraries named alike (`Movies`, `Movies-4K`): each gets its own card, also when the other one's backup is newer
- [ ] Completion: "Cards regenerated at <time>", a **Job History** row, and the completion email (to `notification-email`) listing per-library results; failures use the "Completed with failures" subject
- [ ] Leave the page and come back during a run: the panel resumes from the job record (progress and Cancel still work — the worker runs in its own scope and reads cancellation from the database)
- [ ] `replaceAllImages` is **never** `true` and `metadataRefreshMode` is **ValidationOnly**: a run against a library must not rewrite any artwork inside it — spot-check a few movie/episode image mtimes before and after (the 2026-08-30 incident rewrote ~2,200 files with `true`)
- [ ] When a run finishes (success, with failures, or cancelled from the page), card backups under `media-cards/` are pruned to the **newest three per library**: older ones go however recent they are, the newest stays however old it is. The operation log reads `Removed N card backup(s) beyond the newest 3 per library`
- [ ] With more than three backups for one library and a single old backup for another, only the first library loses files

## 15. Jellyfin > Cast & Crew Update

- [ ] Page loads, shows info box
- [ ] Click "Start Update" — job starts, progress bar appears
- [ ] Click "Cancel" — job stops (verify via progress stopping and status changing to Failed)
- [ ] Navigate away during a running job, come back — job still shows progress (worker survived page navigation)
- [ ] Job history table shows completed/failed jobs
- [ ] If a previous job got stuck in "Running" state — it should now be clearable (fail on cancellation)

> **A run that processes thousands of people and adds almost no images is the expected result — do not
> file it as a bug.** The job now genuinely asks Jellyfin to fetch (`POST /Items/{id}/Refresh`; it
> previously issued only a `GET`, which fetched nothing). But measured against a real library, TMDb had
> a profile photo for **0 of 6,545** in-media people missing one, and Jellyfin's own `/RemoteImages`
> returned nothing for **0 of 309** sampled — against a control group of known actors that returned 10
> images each. The people without images are overwhelmingly guest stars and crew with no catalogued
> headshot anywhere. This job matters for **new** media arriving with photographed cast.
>
> To test the *mechanism* rather than the yield: pick one person the job processed and check
> `GET /Items/{id}/RemoteImages?type=Primary`. If it returns candidates, the job should have downloaded
> one; if it returns none, there was nothing to fetch and the job behaved correctly.

## 16. Dependency Version Management (ADB Update Fix)

- [ ] Settings > Dependencies: Check ADB — version appears (not "Not found" if installed locally)
- [ ] ADB shows correct local version, not a stale system PATH version
- [ ] If ADB update available: "Update" button resolves to a versioned URL (not `-latest-`)
- [ ] After updating a dependency: no infinite update loop (status stays "Up to date")
- [ ] Neither Node.js nor scrcpy appears in the dependency list (node removed in v1.0.0; the orphaned scrcpy dependency was later dropped — CM invokes neither directly).
- [ ] The Imaging Tools deps appear and resolve locally: **magick** (GitHub source), **vtracer** (GitHub), **potrace** (DirectUrl) — each shows a local version after Check, not "Not found" (they're pre-seeded into the MSI). magick's Check parses `ImageMagick 7.1.2-25`; vtracer's parses `VTracer 0.6.4`; potrace's parses `potrace 1.16`.

## 17. Cast & Crew Email Notifications

- [ ] Set a notification email in Settings > General
- [ ] Run a Cast & Crew update — on completion, email is sent with summary
- [ ] Cancel a running Cast & Crew job — email is sent with cancellation notice
- [ ] If no notification email is set — no error, notification is silently skipped

## 18. Imaging Tools (magick + Svg.Skia + vtracer + potrace)

Top-level sidebar section (after Cameras). All six tools accept an image via drag-and-drop or the File System Access API picker (Chrome/Edge) and save via the browser download / native save dialog. magick / vtracer / potrace are bundled (auto-installed); verify they show **Found** in Settings → Dependencies first.

- [ ] In Firefox, each tool shows a path field instead of the picker and saves next to the source. Converting `photo.jpg` to JPG leaves `photo.jpg` as it was and saves `photo (1).jpg`; a second run saves `photo (2).jpg`. On Windows the same holds for `photo.JPG`

### 18a. Sidebar + routing

- [ ] Sidebar shows an "Imaging Tools" group after Cameras with six entries: Icon Converter, Format Converter, Image Resize, SVG Rasterize, Magic Wand, Tracing
- [ ] Navigating to each entry updates the TopBar breadcrumb to the matching tool name (Icon Converter / Format Converter / Image Resize / SVG Rasterize / Magic Wand / Tracing)
- [ ] **Legacy redirect:** open `/utilities/icon-converter` directly in the URL bar → it `replace`-redirects to `/imaging/icon-converter` (no back-button trap)

### 18b. Icon Converter (`/imaging/icon-converter`)

- [ ] Upload a PNG image; select sizes; click Convert
- [ ] Download link appears — `.ico` downloads successfully and opens as a valid multi-size icon
- [ ] UI stays responsive during conversion (not frozen)

### 18c. Format Converter (`/imaging/format-converter`)

- [ ] Source readout shows width × height / format / alpha after picking an image
- [ ] Target-format dropdown lists exactly: PNG, JPG, WEBP, AVIF, TIFF, BMP, GIF (no HEIC)
- [ ] Quality slider appears only for lossy targets (JPG / WEBP / AVIF), hidden for PNG / TIFF / BMP / GIF
- [ ] Convert PNG → WEBP and PNG → AVIF; output downloads and opens correctly
- [ ] Output filename uses the chosen extension
- [ ] An animated GIF and a TIFF with two pages: to PNG, JPG and BMP the first picture comes out, and the page says "Only the first of N frames was used."; GIF → WEBP stays animated. Magic Wand and both kinds of Tracing take the first too, and say so

### 18d. Image Resize (`/imaging/image-resize`)

- [ ] Original-dimensions readout shows after picking an image
- [ ] Pixel mode: set explicit width/height, resize, verify output dimensions
- [ ] Percentage mode: e.g. 50%, verify halved dimensions
- [ ] Max-dimension-fit mode: longest side capped, aspect ratio preserved
- [ ] Output preserves the source format; filename is `<base>-resized.<ext>`
- [ ] An animated GIF resized by pixels still plays as before, with every moving part in its place

### 18e. SVG Rasterize (`/imaging/svg-rasterize`)

- [ ] Pick an `.svg`; rasterize to PNG (rendered in-process via Svg.Skia, no magick)
- [ ] Output PNG dimensions match the requested size; transparency preserved
- [ ] Rasterize to ICO option produces a valid icon

### 18f. Magic Wand — background removal (`/imaging/magic-wand`)

- [ ] Pick an image with a clean background; click a spot of the background
- [ ] Drag the tolerance slider — the **preview** updates live per change (in-process SkiaSharp flood-fill; snappy even on a large image because the preview is downscaled to ≤800px longest side)
- [ ] Toggle Contiguous vs Global — Contiguous clears only the region connected to the spot you clicked; Global clears every matching pixel
- [ ] Click Apply — the **saved** PNG is rendered authoritatively by magick (may differ slightly from the preview) with the background transparent
- [ ] Save the result; reopen — background is transparent

### 18g. Tracing — raster → SVG (`/imaging/tracing`)

- [ ] Color mode: trace a colorful raster via vtracer; output SVG opens and resembles the source
- [ ] Tune vtracer knobs (mode pixel/polygon/spline, filter speckle, color precision) — output reflects the change
- [ ] Monochrome mode: trace a black-and-white raster via potrace (magick first makes a bilevel BMP, then potrace traces it); output is a clean single-color SVG
- [ ] The "Open in svgedit" button is present but **always disabled** with a "Coming soon" tooltip (placeholder for a future task)
- [ ] If a tracer binary is missing, a clear error surfaces (not a silent failure)

## 19. Utilities > File Unblocker (Windows only)

- [ ] Enter a valid directory path — files are unblocked, count shown
- [ ] A folder with a curly apostrophe in its name (`Tom’s Files`) works the same
- [ ] With one downloaded file read-only and one held open by another program — no green line, both numbers are shown, and the other files are unblocked
- [ ] Enter a non-existent path — "Directory not found" error message
- [ ] Path with spaces works correctly

## 20. TopBar

- [ ] Update badge (bell icon) hover has visible background change
- [ ] If dependency updates available: badge count shows

## 21. Navigation Edge Cases

- [ ] Navigate to `/settings/nonexistent` — shows "Unknown settings section" message with link
- [ ] Navigate to `/android/googletv` without a device — first Google TV device is selected (no crash)
- [ ] Navigate to `/android/phone` without a device — first Android Phone device is selected (no crash)

## 22. ws-scrcpy-web Integration

- [ ] If ws-scrcpy-web is configured and running: "Screen mirroring unavailable" does NOT show
- [ ] If ws-scrcpy-web is stopped: the mirror does **not** switch to the "Screen mirroring unavailable" alert — `IsRunning` only means a URL was resolved at startup. It falls through to the iframe, which shows the browser's own connection error; the alert is reserved for a definite framing refusal (TECHNICAL_GUIDE §4)
- [ ] ws-scrcpy-web is external — CM does not spawn or restart it; after you restart your own ws-scrcpy-web instance, the mirror re-checks framing only when it initialises (`CheckEmbedAsync` runs once, in `OnInitializedAsync`) — re-open the dashboard to re-check; the stream URL itself is re-resolved on every render. No CM-side readiness wait
- [ ] **Changing the URL applies everywhere without a restart.** With mirroring working, edit **Settings > General > ws-scrcpy-web URL** to a port with nothing on it and save. Every surface must follow the new value, not just Power Tools: the inline mirror stops showing a working stream, **Scan Network** reports it cannot reach ws-scrcpy-web at the *new* URL (not the old one), and **Dependencies > Check** reports ws-scrcpy-web unreachable at the *new* URL. Set it back and confirm all three recover — still with no restart
- [ ] **A blank URL cannot be saved, and a legacy blank does not break Dependencies.** Clear the ws-scrcpy-web URL field and blur: the field refuses it ("Enter a full URL including http:// or https://…") and the stored value is unchanged. A blank already in the database — from a build before the field validated on save — is repaired to `http://localhost:8000` on every read, so **Dependencies > Check All** completes; that half is pinned by `CheckDependency_WsScrcpyWeb_BlankUrlSetting_PingsTheDefault_InsteadOfThrowing` rather than reproducible from the UI
- [ ] **Stream quality refresh does not kill mouse input** (race condition fixed)
- [ ] **Offline devices do not crash ws-scrcpy-web** (WebSocket close reason truncated)

---

## Quick Smoke Test (5 min)

If you're short on time, just hit these:

1. [ ] App starts, home page shows a card for each module and one for Settings
2. [ ] Theme toggle works, page title updates on navigation
3. [ ] Sidebar expand/collapse persists across refresh
4. [ ] Settings > General: SMTP fields save without reverting
5. [ ] Settings > Cameras: save a camera, verify name shows in sidebar after refresh
6. [ ] Settings > Dependencies: badges are styled, disabled buttons are dimmed
7. [ ] Jellyfin > DB Date Update: start a run, verify Step 5 reports Jellyfin online (healthcheck or post-start log marker), not a false "failed to start"
8. [ ] Edit a device, cancel — verify original values unchanged
9. [ ] Google TV mirror: clicks work, survive stream refresh
10. [ ] Cast & Crew update sends email on completion (if notification email set)

## Settings Grid Redesign (2026-05-05)

### Sub-nav order

- [ ] `/settings` left rail order: General → Jellyfin → Android Devices → Cameras → Dependencies.

### General page

- [ ] General section row order: Re-run Setup Wizard, Timezone, Theme.
- [ ] Theme cell shows the hint "Also available from the icon in the top-right of every page."
- [ ] Theme buttons toggle theme immediately.
- [ ] Email (SMTP) renders as 4-row 2-col grid; per-field auto-save still works.
- [ ] Test Email button alone in the bottom row.
- [ ] ws-scrcpy-web URL field is editable; blur saves with "ws-scrcpy-web URL saved." (no restart — every page resolves the setting per request).
- [ ] A value with no scheme (e.g. `localhost:8000`) is rejected with "Enter a full URL including http:// or https:// — for example http://localhost:8000".
- [ ] A pasted trailing slash is stripped before storing.
- [ ] Docker executable path field is editable; blur saves with "Docker path saved." notification (or "Docker path cleared." when emptied).
- [ ] Hover over any settings row — background-color transition is subtle (~280ms ease-out, partial opacity); no abrupt color flip.

### Jellyfin page — non-migration sections

- [ ] Docker Compose parse-result table shows only Container Name + Database Path (no Backup Directory).
- [ ] Save & Parse button under Docker Compose persists the path AND reparses YAML (compound action; only explicit save button on the page).
- [ ] Jellyfin API fields (URL, key, user ID) auto-save on blur; reload page to verify all three persisted.
- [ ] Cast & Crew notification email auto-saves on blur; reload to verify.

### Jellyfin page — Logging, Backup & Retention

- [ ] Section title reads "Logging, Backup & Retention".
- [ ] Three rows: Backups path, Logs path, Retention day count. Path/value changes auto-save on blur.
- [ ] Stats show file count + total size for Backups, file count for Logs.
- [ ] Backups path migration: change path to a new empty dir → existing `jellyfin_<date>_<time>.db` backups **and the `media-cards/` folder** move; notification confirms the combined count.
- [ ] Logs path migration: at least one log file likely locked → partial-success notification mentions the locked file by name.
- [ ] Retry-after-restart-or-rotation: re-blur the path field to migrate remaining files.
- [ ] Retention day count persists on blur.

## External Dependencies Refactor (2026-05-05)

### General Settings — External Dependencies section

- [ ] Settings → General page has an **External Dependencies** section (was: "ws-scrcpy-web deployment").
- [ ] Section intro paragraph mentions scanning features need ws-scrcpy-web running.
- [ ] **No** Managed/External radio toggle.
- [ ] ws-scrcpy-web URL field is editable; blur saves with "ws-scrcpy-web URL saved." (no restart — every page resolves the setting per request).
- [ ] A value with no scheme (e.g. `localhost:8000`) is rejected with "Enter a full URL including http:// or https:// — for example http://localhost:8000".
- [ ] A pasted trailing slash is stripped before storing.
- [ ] Docker executable path field is editable; blur saves with "Docker path saved." notification (or "Docker path cleared." if emptied).

### Dependencies page

- [ ] docker row: Installed/Latest/Status/Install Path/Actions all visible (no colspan merge).
- [ ] docker row: Install Path column shows the configured path (or "Not configured (set in General Settings)") in muted text — **no editable input, no Reset button**.
- [ ] docker row: **No Update or Install button** — only Check + project-link.
- [ ] ws-scrcpy-web row: same shape — read-only Install Path showing `External: <url>`, no Update button.
- [ ] After configuring a valid Docker path on General Settings, the Dependencies page Docker row shows actual installed Docker version after Check (not `–`).

## Sidebar Fly-out (2026-05-05)

- [ ] Collapse the sidebar via the `<` toggle.
- [ ] Click any section icon (Android Devices / Cameras / Jellyfin / etc.) → fly-out panel opens to the right of the icon, vertically aligned with it.
- [ ] Panel header shows module name + icon. Below it, nav entries match what the expanded sidebar shows for that module.
- [ ] Click a different section icon → previous fly-out closes; new one opens.
- [ ] Click a link inside the fly-out → navigates and closes.
- [ ] Click outside the fly-out (on the page background, main content, or another icon) → closes.
- [ ] Press Esc with the fly-out open → closes.
- [ ] Toggle sidebar back to expanded while fly-out is open → fly-out closes.
- [ ] Resize browser window while fly-out is open → fly-out closes (acceptable v1 behavior).
- [ ] Active route highlight survives inside the fly-out (current page is highlighted in the fly-out's link list).
- [ ] Animation: 200ms slide-and-fade-in on open; not twitchy on rapid icon clicks.
- [ ] Empty module (zero visible nav entries) — clicking its icon when collapsed is a no-op (no empty panel).
