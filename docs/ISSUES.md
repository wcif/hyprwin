# Core issues and regression checks

The first column gives the current status. The remaining columns preserve the original findings and reproduction steps for reference. **Fixed** identifies the regression check for the code change. **Needs me** marks the manual scenario in that row. **Open** marks outstanding work.

## Task 3 visual review on Windows 10 19045

**Win+Q focus race.** Run 52536091418 showed Windows activating the previous tile
between hide and destruction. Remember an active close for up to 250 ms and accept
only a tiled successor on the same workspace. Check expiry on a private desktop.
The hosted test minimizes its overlapping fixtures and verifies the actual pointer
target again immediately before Win+Q.

**Hosted desktop focus.** The screenshot from [run 52535318027](https://github.com/masthierryi/hyprwin/actions/runs/52535318027)
also showed Character Map and the runner console above the tiles. Wait for the launched window
before closing it and confirm its process exits. Start hover from a managed foreground window
with the target exposed. Keep the hit test and both focus assertions.

**0.9.1 release checks.** In [run 52534471206](https://github.com/masthierryi/hyprwin/actions/runs/52534471206)
the test tool covered a lower tile's center at 1024×768. Hover over the exposed side, verify
the hit window, then check focus before and after close. A separate restart check raced the
config writer. Wait for the replacement manager's status before reading its new file.

**0.9.1 packaging.** [CI run 52519212285](https://github.com/masthierryi/hyprwin/actions/runs/52519212285)
failed on the removed PARITY.md file and on a pending pipe write in the smoke fixture.
Validate the shipped README in the portable ZIP and wait for the startup status write to complete.
The installer job also builds and checks the standalone Daily executable. Release assets include
Daily, Setup, the portable ZIP and a SHA-256 manifest.

**Daily executable, supersedes the shortcut setup below.** The Daily publish profile packages
one self-contained Windows x64 GUI executable. Both shortcuts point directly to it without
arguments. The reviewed Lua is the embedded first-run file. The timed PowerShell script is
only a test harness. Normal launches have no deadline, trace capture or recovery child.
After a force-stop, start HyprWin again or run `hyprwin.exe --restore` for recovery.

**Binary verification.** The new embedded-settings test initially saw unset animations.
The final EXE contained the exact reviewed Lua bytes, matching the existing user file.
On a private desktop it ran with no arguments, tiled two consoles, swapped them by handle,
paused, resumed and quit with a single manager process. The invisible desktop had no focused
console for an untargeted swap. Release built cleanly and all 181 unit tests passed.
The animated restart check initially contacted the pipe too soon. Waiting for the restarted
manager to create its config fixed the test. Both restart and standalone repair passed.
Manual check on the main desktop: launch Daily and verify motion and continued operation
past 15 minutes, then quit with Ctrl+Alt+Shift+Q.

**Daily startup.** Both Daily shortcuts launched a standalone EXE without arguments. The EXE,
manager DLLs and Lua contents matched the running review, but the shortcuts bypassed the launcher.
Git now tracks the original script at `artifacts/task3-review.ps1`. The desktop and Daily folder
shortcuts both run `pwsh -NoProfile -File .\artifacts\task3-review.ps1` from the repository root.
The standalone copy is archived under `HyprWin Daily\old\Standalone Daily`.

**Startup check.** Compare each shortcut's target, arguments and working directory to that command.
With no manager running, start either shortcut and check for the repository's Release EXE with
`--config` pointing to `artifacts/task3-review/review.lua`, a new `idle-*.log`, the recovery watchdog
and the PowerShell deadline guard. Quit with Ctrl+Alt+Shift+Q before checking the other shortcut.
CI uses `-ValidateOnly` to check the generated Lua and verify the shutdown pipe owner.

**Verification.** Both saved command lines matched the live PowerShell process. The original script
and Release build produced byte-identical Lua in validation. A temporary checkout built without
warnings or errors and passed all 181 unit tests. Both IPC modes and the three-second motion test
initially refused to run alongside the active manager, then passed after its scheduled exit.
The remaining local stages passed on the first run. The shortcuts were inspected without launching
another desktop session.

**22:23 review, scheduled stop.** The manager started at 22:23:00. The launcher printed its timeout warning and the recovery file changed at 22:38:00. The old launcher killed the process, skipping normal tray cleanup. The origin of all three icons is unconfirmed. The launcher now requests a normal quit about five seconds before the independent kill deadline. Both review modes passed `-ValidateOnly` with a disposable pipe verifying the server PID. At the next timed review, check for a clean exit and a cleared tray.

**22:23 review checks.** Release built with zero warnings and errors. All 181 unit tests and all private desktop stages passed, including recovery, 10 single-move landings in a three-second sample and zero steady frame allocations on both threads. The local report records a whitespace failure in the browser fixture. Corrected the initializer and reran the solution whitespace check successfully. Physical presentation, the 15-minute deadline, global input and a long soak were not exercised. Explorer can flash independently of HyprWin.

**22:23 review, empty workspace.** At 190236.71 ms a destination border was drawn before the first show request at 190236.86 ms. The private `--slides` test recorded 50 border draws before reveal when returning from empty workspace 3. Keep incoming border windows hidden during arrangement and the slide, then restore them with their clients. The rerun counted zero premature draws, restored both borders and passed reversal and alpha recovery. Check empty 3 to populated 2 on screen.

**22:23 review, unequal Explorer swap.** With one slow folder view, the two thumbnails submitted five unpaired frames and their coordinates or widths drifted apart in eight frames. Start the exchanging folders together after painting, with a bounded wait and independent cleanup. The private `--explorer` rerun counted 22 paired updates, zero partial updates, zero drift and zero stale DWM source sizes. Each folder moved and revealed once. Look for trails and uncovered corners on a physical display, including rapid reversals.

**22:23 review, Explorer and Waterfox.** The trace shows a moving thumbnail before the folder redraw. In `--explorer`, a delayed child view reproduced one background erase and five early frames. Covered folder resizes now keep existing pixels and queue a frame and child repaint without erasing. Wait for visible children as well as the parent, bounded by the existing 120 ms paint timeout. In both swap directions the rerun recorded zero erases, zero early frames and one redraw. Check the real dark Explorer view for white frames in both directions.

**22:23 review, Waterfox.** The trace showed 465 and 470 px requests with the bypass flag, then two 502 px frames. The private `--browser` test reproduced both clients shrinking on exchange. Moving between equal layout boxes now keeps a refused dimension when both slots are smaller, even across different edge gaps. The rerun kept both at 502 px and a deliberate resize changed the split. The layout still uses 465 and 470 px. Applications can still exceed their slots after a bypassed placement. Check the fourth split, a workspace round trip and two swaps with real Waterfox.

The four Win+mouse release orders passed on screen. The 15-minute stop was the review watchdog. Keep the gesture release logic and smoke checks. The masking key changed after the screenshot investigation.

**2a1, 2a3, 2f1, 3 at 150%.** A refused size caused a fifth client write in the two-tile test. Default verification now accepts size mismatches without retries, moving the sibling or releasing the tile. Gap-driven Dwindle redistribution and legacy minimum handling require `float_on_minimum_size = true`. Ordinary moves and explicit drag changes remain separate.

**2a2.** The full-source check failed on three split geometries. Omit the DWM source rectangle so the full image stretches with the frame. Check that both half-width and double-width splits retain all four corners.

**2a3 and 2c1.** The preview had a rectangular surface above the clients. The private check now verifies an edge point belongs to the preview and a center point does not. Both drop and resize previews use that same hollow region.

**2c1.** The open and window default tests failed with the old damping. Critical is now standard. `underdamped` selects the old spring. Location notifications and regular ticks use the frame sent to the thumbnail or window for border placement, including the final frame.

**5.** Numbered workspaces now slide the width of their monitor. The clipped slide uses a live thumbnail even with native window movement. Keep real clients at home and use a fade if clipping is unavailable. Interactive fade coverage opts into that style.

**4.** Pause, quit and crash recovery now keep the current geometry. The private IPC test reproduced the old pause reset and verifies all three paths, including the real recovery child. Only explicit in-session commands restore a previous placement.

**2g1 / AFK.** An invisible helper caused a Border draw at 1148 ms and SetWindowPos/Z at 1149 ms. The same 10 s idle test now has zero writes and thumbnails. Sweep repairs only a reversal or a crossing with another client. Run `pwsh -NoProfile -File .\artifacts\task3-review.ps1 -TraceIdle` and stay idle for 35 s. The timestamped `artifacts/task3-review/idle-*.log` includes 5 s startup, 30 s idle, WinEvents, sweeps and native writes. Ghost hiding uses alpha, not DWM cloak. Live desktop blink still needs confirmation.

**2a3 / Explorer.** A private opening moved its thumbnail before placement. Openings now register at zero opacity, place the hidden source once and wait for paint. Resizes keep the live cover while the client has an update region and through the next frame, bounded at 120 ms. The backing DIB is transparent and reveal precedes teardown. This checks Win32 sequencing only. Explorer and GPU presentation still need visual confirmation.

**2e1, 2b1, 2h1.** Select the client under the stationary cursor after layout when hover is enabled. Queued keyboard reversals reuse the published frame and request a tick immediately. A managed drag skips focus over an unmanaged topmost or elevated foreground. Private checks cover focus selection, immediate reversal and simulated privilege. Physical Z-order still needs review.

**3:57 PM launcher.** The manager log in `%LOCALAPPDATA%/HyprWin` recorded launcher closure at 16:01:36, Explorer closure at 16:01:38 and stop at 16:24:18. All ten initial terminals were classified as tiles. The old optional trace produced no file until completion. Review now always creates `artifacts/task3-review/idle-*.log` at startup and flushes twice a second for five minutes. Compare the first 35 idle seconds to 30 s after closing only the launcher. Reconcile includes foreground and client count. The independent timeout survives console closure. The old log lacks per-frame data to identify the flicker source.

**Eight terminals and native sizing.** Dwindle and Master both returned 160 px for a requested 1 px. Removed the 10% limit and the scaled 100 px drag floor. Gaps already collapse to preserve one pixel. `--terminals` opens eight real cmd consoles on a private desktop without pointer movement. All eight slots remained tiled and disjoint, including the 1 px slot where conhost drew 2 px. Two idle sweeps had zero writes. `bypass_size_limits` defaults off and is on in review. It applies SWP_NOSENDCHANGING only at final placement of visible, responsive, ordinary managed tiles. The refusal fixture passed. Windows Terminal, Explorer, Chrome, Notepad and Settings still need the live A/B test. No native size is guaranteed. Recovery never restores a pre-session placement.

**Drag dimming retest.** The hollow window still had an interior-sized layered composition target. A failing surface test now requires a thin, unlayered HWND. Drop and resize draw four solid edge strips on the visual thread, with no tint, opacity transition, backdrop or interior. Default active and inactive opacity are both 1. Preview sampling allocated zero bytes across 120 updates. Verify the physical Win hold separately.

**CabinetWClass.** A fixture with an app-owned layer reproduced 35 real placements on fallback open. It now observes one placement with SWP_NOCOPYBITS and one queued child redraw. Splitting two folder fixtures produced two placements, two redraws and one covered reveal. Erase is requested only while covered. The trace identifies ExplorerFallback, placement flags and redraws. A real dark-mode Explorer launch still needs visual confirmation.

**19045 review verification.** `pwsh -NoProfile -File .\artifacts\task3-review.ps1 -TraceIdle` uses the regular Release build, ghost, critical damping and slide. Add `-NativeLimits` for a second run without the bypass. `--notepad` on a private desktop requested 90×72 outer pixels on classic Notepad. Windows returned 136×72 normally and 90×72 with the flag. The live trace includes client type, requested and observed dimensions, and placement flags. Check Explorer, Chrome, Windows Terminal and Settings in both modes. Release built with zero warnings and errors. 174 affected unit tests passed, as did isolated recovery with and without motion, keyboard reversal, preview, eight consoles, Explorer policy and idle. One initial handoff allocation check failed, then two isolated builds measured zero bytes without relaxing the assertion. Steady motion measured zero bytes on both threads, first moving frame at most 24.73 ms across five samples, zero thumbnails idle. No physical input smoke or long soak was run.

**Faster window motion.** The previous default failed the 300 ms timing check at 470 ms. Retimed the same critically damped spring for windows and opening. Lua duration overrides still work. In the private ghost profile, four swaps revealed at 318–323 ms and one resize at 336 ms. First movement was within 24.08 ms. The allocation sample ends 50 ms before landing so it measures steady movement.

**Display flash on Win+mouse down.** Six screenshot timestamps matched the 20:47 test. The full-display thumbnail host appeared only on release. Both Win-key regression cases failed with the old F24 mask. Replaced it with a tagged F13 pair, retaining the queued dispatch, repeat suppression and physical release handling. The 20:50 live retest on Windows 10 19045 confirmed no flash or Start activation for either button in either order. Zero new screenshots were created. Release built with zero warnings and errors. All 83 affected unit tests, preview and motion profiling passed.

**Workspace 2 flicker.** The 20:50 review recorded 482 client restacks and 253 border repairs. The first client restack followed switching to an Explorer folder. Both WorkerW and Progman had the same process ID as the folder and the tool-window style. Adding these surfaces below the private clients caused two Z-order writes on the first sweep. Reuse the shell-class exclusions in the palette paths. The 10 s rerun recorded zero writes and zero thumbnails, including unchanged refresh and simulated unlock.

**Inward resize.** Raising a client after the preview shrank inside it hid the edges. The four non-activating three-pixel strips now move together via DeferWindowPos above the client. The private preview test verifies all four remain above a late raise, the center remains uncovered and no real resize occurs until release.

**Resize latency.** The divider benchmark timed the single real resize request at 317.2 ms. A dedicated 180 ms default for explicit resizes brought that to 198.9 ms in the first rerun. The profile checks for one request within 250 ms and samples allocations before teardown. Moves, swaps and open keep their existing timing.

**Workspace slides.** The review trace showed the incoming Explorer reveal about 14 ms before the outgoing pair. Start both sides after preparation and journal writes, including their fallback fades. A quick reversal used to reveal one client and remove its thumbnail mid-slide. The new private `--slides` check keeps both thumbnails through reversal, then verifies one reveal per window, correct visibility and zero registrations at rest.

**Heavy windows, 21:09 review.** Waterfox received 14 placements in 220 ms and grew from 465 to 502 px on its own. A browser fixture that owns its layer reproduced 15 placements and zero redraws. Ghost fallback now resizes once and invalidates children without erasing. Pure moves use SWP_NOSIZE and the review bypass applies only on shrink. A 90 ms layer delay previously exposed Explorer during open. Allow up to 160 ms for resize setup and place a covered source before the first moving frame. The rerun recorded one covered Explorer reveal, one browser placement and repaint, and a resize request at 23.37 ms versus 198.33 ms in the prior profile. These are Win32 measurements. Check live content and native minima on screen.

**Workspace group motion, 21:09 review.** Six thumbnails became ready over 30 ms. Waterfox had a fully opaque constant-alpha layer and no thumbnail. In a three-client test, delaying the second registration caused five early frames and dropped a client. Wait up to 80 ms for the group, slide over 300 ms and commit the manager's samples together. A shared start alone gave one complete update and 56 partial ones. Six reruns of the batched handoff recorded 27–29 complete updates each and zero partial ones. Simulating a 36 px native width excess exposed 26 frames of drift. Three reruns preserved the displayed dimensions and relative offsets through reversal. Quit and recovery restore borrowed alpha without removing the app's style. These checks measure submitted thumbnail rectangles. Physical DWM presentation still needs review.

**Quit geometry regression check.** The first disjoint animation frame still had a client at x=962 with width 948. Its actual target was x=965 with width 945. Wait for both target rectangles before recording the baseline and keep the exact post-quit comparison. Two animated IPC reruns and one still rerun passed, including watchdog recovery. No shutdown behavior changed.

**Frame handoff check.** The desktop fixture reported 49,200 bytes once after a one-call warm-up while the motion profile recorded zero on both threads. Isolate the complete 10,000-iteration loop, measure warm-up separately and keep the zero-byte assertion for all 10,000 measured handoffs. The next run measured zero in both passes. The original one-off allocation has not been attributed.

## Task 3 on Windows 10 19045

**Start on Win release, verified on both buttons in both orders.** The paired Ctrl build still opened Start on Win-first left and right drags. A temporary hook trace with injected input recorded Win down at 20589265, left down and both tagged Ctrl events at 20589359, Win up at 20589640 and left up at 20589671 ms. Mouse-first gave 20588390, 20588500, 20588781 and 20588812 ms respectively. Keyboard flags were 0x10 down and 0x90 up, mouse 0x01. The normal synthetic cases retained foreground. A same-tick burst lost foreground to Explorer despite the mask. These traces cannot establish the shell's treatment of physical input.

Both Win-key tests failed the non-modifier mask assertion. The hook now posts a tagged F13 pair instead of tapping Ctrl, ignores Win repeats during the consumed chord and passes the physical release. Test both orders, each button, bare Win, Win+L and ordinary typing. A mask that reaches the queue after Win-up is discarded to avoid typing into an app.

**Keyboard cursor.** The generated config failed the default-on test. Keyboard commands now use the destination frame, including moving floats. Hover ignores the warp and old occupant until arrival or a real crossing. Existing `cursor_warping = false` remains an opt-out. The interactive smoke checks center coordinates after focus, swap, move and workspace changes.

**Idle blink, visual retest pending.** The private `--idle` fixture traced position, stacking, show/hide, alpha, border and thumbnail writes. Ten idle seconds had zero writes and zero registrations even before the fix. Reapplying identical settings caused four border paints, four restacks and two alpha writes. One border still showed the penultimate frame (1–2 px off). Deduplicate identical states, repair only displaced borders, verify final frames and check actual opacity before restoring it. The rerun had zero writes including unchanged refresh and simulated unlock/shell notifications. Those notifications reconcile displays and reset hooks or shell COM state. They do not select a different backend. No evidence ties the reported improvement to a host reset. A physical lock and Explorer restart were not performed.

**Elevated terminals, Contract 11.** With a non-elevated manager, elevated cmd and Terminal remain unmanaged and float under Windows UIPI. This is expected. Alt+Tab and normal dragging should work, with no reserved tile, hidden window or stuck modifier. The private restricted-client simulation passed. Actual elevation was not attempted.

**Backend audit.** Task 2 automatically tried a ghost for every eligible motion. `animation_backend` now defaults to `"window"`. Use `"ghost"` explicitly in the private single-move test and during visual review. A real move across monitor boundaries falls back to window frames to avoid clipping to one host. Workspace slides remain clipped.

**Thumbnail aspect experiment, superseded by review 2a2.** The 1920×1080 to 3840×1080 case failed with the full source. The experimental DWM path centered a 1920×540 crop while expanding to 2× width, then shows the entire repainted client at landing. Narrowing crops the sides instead. This keeps proportions and one real resize, with temporary loss of edge content. Check titles, corners and the transition back to full content on real apps.

**Resize preview.** Before the fix the `--preview` fixture counted 62 client writes for 32 pointer samples before release. The new outline leaves both clients and split ratios alone. The private check passed zero writes until release, a single resize per tile with animations off and no resize on cancellation. With animations enabled, release starts normal motion. Check slow apps, the nearest corner and the opposite inner divider at a screen edge.

**Spring timing.** Unit mass and stiffness 238.12 give 1.88% peak overshoot at 328 ms for damping 24.21. The raw spring stays within 1% after 420 ms and 0.5% after 469 ms. Critical damping (30.8623) has no overshoot from rest and reaches those thresholds at 431 and 482 ms. Both use a smooth final 50 ms taper to exact rest by 470 ms. Reversal tests include the derivative of that taper. Previously a fixed 540 ms gate preceded the final request, plus frame scheduling, async client acknowledgement (up to 120 ms under cover), teardown and polling. This accounts for most of the 570.88 ms median. The historical trace lacks phase timestamps to attribute the 1186.42 ms maximum.

**Release timing.** On the separate Release build all five first moving updates were within 26.38 ms. Manager/visual samples were 103/170, both zero bytes, with zero registrations at idle. Resize paint arrived 1.66 ms *after* reveal on this run, exposing a race when the async resize was acknowledged on the same tick.

**Resize reveal.** A deterministic same-tick acknowledgement test failed before the change. A size-changing ghost now covers the first confirmed frame and republishes the final bounds, with the same 120 ms limit. Moves without size changes need no extra frame. The Release rerun recorded paint 28.21 ms before reveal, removal 0.25 ms after reveal and one real resize. The slowest first moving thumbnail update was 31.21 ms.

**Teardown ordering.** One swap unregistered at 515.79 ms while the reveal finished at 515.88 ms. An independent visual tick during a deliberately delayed alpha restore reproduced the gap. Publish closure only after the source is restored. The visual thread can then remove the thumbnail without racing normal reveal.

**First movement.** One first moving update took 36.34 ms. The visual thread now requests a coalesced frame as soon as registration is ready and startup falls back after a 33 ms budget. The private test still observed 38.27 ms with a sleeping message pump. Waking on posted messages like the real manager eliminated that extra scheduler wait. Three final Release profiles measured worst first movements of 18.48, 18.32 and 16.97 ms across five motions each, including release from a resize preview. All three had zero steady managed allocations on both threads, zero idle registrations, and passed delayed reveal. This is a submission-time check on the private desktop. Real mixed-DPI presentation remains a manual check.

## Part A verification

**Fixed** — `HyprWin.Smoke.DumpZOrder` captures the fixture order before the screenshot on failure. Read the foreground handle and the Dialog and Tool positions relative to A and the foreground fixture. The smaller Z index is higher. Hidden and absent windows are labelled separately.

Foreground activation can finish raising a tile after the focus event. HyprWin now samples the actual order after focus requests and foreground changes, then checks it on every reconcile even when focus has not changed. Visible tool windows from the same process and owned palettes on the same monitor act as anchors. Only managed clients move in Z-order. The private desktop check `stack repair preserves foreground, geometry and unmanaged palettes` covers those limits.

On Windows 10 22H2 (19045), the Release build had zero warnings and errors. All 159 unit cases, the private desktop fixture, and both IPC modes passed. The first formatting check reported two whitespace errors. The entire local suite passed on rerun after formatting, including another 106 single-move swaps in 60.3 seconds.

**Fixed** with `real recovery child restores both clients`. The watchdog used to read the exit code of a process opened by PID and could exit before repairing the journal. It now waits for exit and repairs directly. A clean shutdown removes its appbar marker. The fixture waits for the previous recovery child before starting the crash case.

**Fixed** with `Program.Soak` in `ApplicationTests.cs`. In 60.4 seconds the private desktop completed 106 IPC swaps. All 106 moved the sampled real window once. Both windows had to be visible, opaque where measurable and at their exact swapped targets, with no thumbnail host left. Median command-to-landing time was 567.79 ms. This measures landing latency, not compositor frame rate.

**Open** — the two-hour endurance run. The guarded command is `pwsh -File tools/local-test.ps1 -SoakSeconds 7200`. Part A exercised the short check only.

The [hosted run for 3aef7c3](https://github.com/masthierryi/hyprwin/actions/runs/52290579764) failed overall. Core and installer passed.

| Status | Hosted check | Evidence |
| --- | --- | --- |
| Fixed | `and the space of the bar is free again` | All five still and five animated Server 2022 jobs passed this check. The original work area returned before relaunch. [Example log](https://github.com/masthierryi/hyprwin/actions/runs/52290579764/job/161712867631) |
| Fixed — `manager ready before startup layout check` separates bounded IPC readiness from the unchanged geometry deadline. In the failed log, `Managing 4 windows` followed the timeout. | `open windows are tiled` | Failed in [one animated Server 2022 job](https://github.com/masthierryi/hyprwin/actions/runs/52290579764/job/161712867778). The Windows 10 private fixture checks `tile real windows` and `tiled before IPC` passed. No matching failure on windows-latest. Only animated windows-2022 jobs are now non-blocking. They still run and upload failure logs. |
| Updated, hosted rerun pending | `windows glide to their new place` | The old five-position assertion failed a covered single move. Its label said 250 ms although the sampler ran 600 ms. Animated attempts 1–2 select ghost and 3–5 select window. Check both final frames, opacity and host cleanup. Require one actual move with a visible host and hidden source, or five distinct positions on the native path. |
| Fixed — `focus verification repairs a late raise`, `sweep restores float, tool and owned palette above a tile` and `sweep restacks scratchpad after late raise` | `floating windows stay above the focused tiled one` and `the scratchpad stays above the focused window` | The private desktop forces the tile above both palettes and the float. Smoke checks Dialog and Tool together after focus and fullscreen exit. Original [floating](https://github.com/masthierryi/hyprwin/actions/runs/52290579764/job/161712867955) and [scratchpad](https://github.com/masthierryi/hyprwin/actions/runs/52290579764/job/161712868324) stacking failures on windows-latest. |
| Fixed — `confirmed activation outranks pending workspace focus`. Smoke verifies E actually acquired foreground. | `one that activates itself is followed to its workspace` | [Animated windows-latest](https://github.com/masthierryi/hyprwin/actions/runs/52290579764/job/161712868170) also failed the subsequent withdrawal and switching checks. |

Master stack proportions are **Fixed** with `Master_preserves_resized_stack_shares_through_open_and_close`.

## Part B verification

Contracts 2 and 7 already have focus history and suspended layout leaves. The private desktop checks previous-client eligibility and exact resized frames. `three tiles restore every frame and split after refocus` also compares the serialized tree after changing the focus target. The interactive SUPER+Q smoke check now verifies pointer preference when hover focus is enabled.

### Task 2B follow-up on Windows 10 22H2 (19045.0)

#### Evidence before the follow-up fixes, 2026-12-28

| Run or manual check | Result |
| --- | --- |
| Two-hour soak, `artifacts/local-test/20261228-095110-125` | PASS. 160/160 unit tests and 12,616/12,616 single-move swaps. Command to landing in ms was 570.88 at p50, 580.51 at p95, 586.37 at p99 and 1,186.42 max. |
| Five repeats, `artifacts/local-test/20261228-122109-965` | PASS. All 23 stages passed. |
| Manual PASS | 3.A1 for no leaked clicks only, 3.A2, 3.A5, 3.B1, 3.B3 including bar and fullscreen, 3.C2 and 3.D. |
| Manual issues | Start on Win release, intermittent swap focus loss and incident 3.C1. See below. |
| Untested | 3.A4, 3.B2 and 3.C3. |

#### Verification after the follow-up fixes

The Windows 10 run in `artifacts/local-test/20261228-135706-927` passed all 11 stages, including 171/171 unit tests, the private desktop suite, both IPC modes and 27/27 single-move swaps in 15.4 seconds. The build had zero warnings and errors. Global-input smoke was compiled only. Live Start, swap focus and UAC checks remain open. Neither long run was repeated.

#### Findings and retests

**Contract 6.** The original run leaked no app clicks but opened Start on every Win+left move and Win+right resize, in either release order. Both button events are consumed. The shell had only a posted, unassigned key (0xE8) to distinguish this from tapping Win. There is no trace of how the shell handled that key. The hook now queues a tagged left Ctrl tap for Win-only mouse gestures and always passes the physical Win release through. Both Win keys failed the mask test before the change. All three shortcut tests now pass. The F24 mask kept Start closed but caused screenshots. The new F13 mask passed both buttons and both release orders without creating files.

**Contracts 2 and 8.** Win+Shift swaps could lose focus when the pointer drifted inside the vacated tile. The hover test reproduced the false entry into the replacement window. The swap keeps the foreground client in workspace history and ignores that replacement until the pointer leaves the old slot or foreground changes. Check Win+Shift+Left and Right with the pointer over the source, nudge it after landing, then cross the boundary and return. The moved window should keep focus until a genuine crossing. The interactive smoke check now asserts the foreground after landing and a one-pixel nudge.

**Contract 11, incident 3.C1 (cause unconfirmed).** The local 2026-12-28 log shows elevated Terminal windows skipped at 13:16:40 and 13:19:33. A managed Terminal appeared on HyprWin workspace 2 at 13:20:57. Three appeared on workspace 1 at 13:22:02–03. There was no simultaneous batch of non-terminal closures at those times. The original browser and chat handles were still in the 13:45 journal on workspace 1 with `Hidden=false`. This is consistent with a workspace change. The log has no debug command trace. A `Closed` line means HyprWin forgot a client, including when it withdrew. It cannot identify who closed it. Neither a specific shortcut nor Windows closing the apps can be confirmed.

Four tests reproduced risks in the old passthrough path. A missed Win release could turn ordinary Enter, Q or 2 into launch, close or workspace commands. Work already queued could also outlive the focus transition. A close command targets one foreground client. Entering or leaving passthrough now invalidates queued work and clears cached key state on the hook thread. Dispatch rechecks changed foreground policy. For an authorized retest on disposable windows, capture `--debug` output and workspace membership before and after elevating Terminal. Release Win while elevated, return, then type Enter, Q and 2 without Win. Expect no HyprWin command and verify the next real shortcut works.

**Default layout.** Fresh workspaces use **Dwindle** with automatic split direction. Both the generated config and the tested local config specify Dwindle. A workspace rule can override it. Win+T toggles the current workspace between Dwindle and Master. Restarting with matching clients and an unchanged configured default can restore a previously toggled Master layout from `session.json`. The final workspace 1 snapshot was Dwindle. Stacking on one side alone cannot identify the earlier layout.

## Original audit

Reviewed the implementation at `4a33af7` against the twelve contracts and eight lessons in AGENTS.md.
The original baseline added tests and diagnostics with whitespace-only application changes.
The tables distinguish existing coverage from code findings and proposed tests. A reproduction recipe
is not a claim that the scenario was observed on hardware.

## Historical local evidence

Windows 10 22H2 build 19045, x64, .NET SDK 10.0.405, one 1920 × 1080 display at 100%.
The SDK used here is under `artifacts/dotnet`. The machine-wide dotnet host had no SDK.

| Part A status and regression check | Run | Observed result |
| --- | --- | --- |
| Fixed — `dotnet build HyprWin.slnx -c Release` | Release build before edits | 0 warnings, 0 errors. Warnings are errors. |
| Fixed — `HyprWin.Tests` | Original unit suite | 149 passed, 0 failed, 0 skipped. |
| Fixed — `HyprWin.DesktopTests` | Original private desktop fixture | 5/5 successful runs, 59 checks per run. No intermittent failures observed. |
| Fixed — `dotnet format whitespace` | Original formatting | 160 whitespace diagnostics. Added a compact initializer style and normalized remaining whitespace. |
| Fixed — `and the space of the bar is free again` | [First hosted run](https://github.com/masthierryi/hyprwin/actions/runs/52198379554) | Core, installer and 10/10 windows-latest jobs passed. All 5 still and 5 animated windows-2022 jobs failed only the check for reclaimed bar space after killing the manager. The failure upload also rejected logs on C: with the checkout on D:. Stage copies on the checkout drive and verify a single-root artifact with logs and screenshots. |
| Fixed — `and the space of the bar is free again` | [Second hosted run](https://github.com/masthierryi/hyprwin/actions/runs/52198851261) | The same 10 Server 2022 jobs failed the bar check at 65 seconds. Failure uploads succeeded. A downloaded archive included build, smoke, current and previous manager logs and two PNGs. One animated job also failed the reload check below. |
| Fixed — `fixing it hides the banner` (fixture correction) | **Medium, flaky test** [fixing it hides the banner](https://github.com/masthierryi/hyprwin/actions/runs/52198851261/job/161415706463) | 1/5 Server 2022 animation runs in the second batch. Float D with a rule, break the config, then fix it and retile D. The screenshot showed no banner and a B–D–A row with correct 10 px gaps. The helper excluded D and compared B with A across it. Supply all four tiles after retiling, only three while D floats, and require the same banner, tiling and gap checks. |
| Fixed — `tiled before IPC` | New fixture during development | Still mode passed. Animated `IPC swaps real frames` and soak `swap 1 lands` failed once each. Both sampled startup motion before the two windows reached their initial targets. Waiting for actual frames to equal both IPC targets resolved the failures. |
| Fixed — `Soak` landing check | Local safety net | 151 unit cases including two 10,000-step sequences. Five runs each of the desktop and both IPC modes passed. The final 60.0 s soak recorded 193 swaps and 3,022 changed-position intervals. Median 13.34 ms, p95 13.67 ms, p99 14.04 ms, maximum 27.18 ms. |

Run `pwsh -File tools/local-test.ps1 -Repeats 5 -SoakSeconds 60` from the checkout.
`artifacts/local-test/report.md` links the current run's logs. Each run keeps its own directory and summary.
The two fixed seeds are 17763 (Dwindle) and 19045 (master). Failures identify the step, workspace,
operation and handle. Rerun with `dotnet test tests/HyprWin.Tests -c Release --filter FullyQualifiedName~WorkspacePropertyTests`.
The model checks independent handle ownership, layout leaves, arranged boxes, gapped frames, attached
outputs and remembered focus, including hidden workspaces. Only simultaneously visible workspaces
share a collision check. Core has no foreground API. The driver supplies open, close and focus events.

The [desktop fixture](../tests/HyprWin.DesktopTests/Program.cs) runs on a verified invisible desktop.
The [IPC tests](../tests/HyprWin.DesktopTests/ApplicationTests.cs) run the application entry point in a
separate process built with a test logger so recovery cannot read or replace the user's journal.
Every connection checks the server PID before writing. The outer job kills the fixture and its descendants
on timeout or parent exit. Timings come from changed `WM_WINDOWPOSCHANGED` rectangles on one window
within a swap. They exclude idle time and cannot establish compositor frame rate, tearing or cropping.

The [interactive suite](../tests/HyprWin.Smoke/Program.cs) sends global input and exercises the shell.
It and the installer/update/uninstall test are reserved for hosted CI. Neither ran on this PC.
The smoke focus helper already retries activation (PR #1). Record failed attempts independently,
even if a later run passes. No lock, power transition, Explorer restart, elevated app, game,
physical hotplug or mixed-DPI capture was attempted here.

## Contract audit

**High** means possible loss of control, window access or correct placement. **Medium** means a
visible interaction defect or unverified integration. **Low** means a cosmetic discrepancy.
**Covered** identifies a matching code path with a regression check. **Check** marks an unverified
case without an established defect. Run manual scenarios only in a disposable session with a timed
watchdog and test-owned windows. Use the emergency pause or quit chords from the README.

Window manager method names below refer to [events and tiling](../src/HyprWin/WindowManagement/WindowManager.cs),
[commands](../src/HyprWin/WindowManagement/WindowManager.Commands.cs), [pointer handling](../src/HyprWin/WindowManagement/WindowManager.Pointer.cs)
and [animation](../src/HyprWin/WindowManagement/WindowManager.Animation.cs).

| Part A status and regression check | Contract | Evidence and severity | Reproduction | Test that establishes success |
| --- | --- | --- | --- | --- |
| Fixed — `Refocusing_an_older_leaf_splits_only_that_leaf_on_its_long_axis` and startup readiness check | 1. Focused split | **Covered** for a focused tile. `Tile` passes `LastFocused` to [Dwindle](../src/HyprWin.Core/Layouts/DwindleLayout.cs). `Place` uses width ≥ height in Auto. A floating or suspended anchor falls back to the last available leaf. | Open A then B. Refocus the older leaf and open C. Repeat with a tall leaf. | `LayoutTests.Splits_alternate_and_shrink_towards_the_newest_window` covers orientation. Manual check that only the refocused leaf splits, horizontally across a wide tile and vertically down a tall one. |
| Fixed — `close selects last focusable client` and `close skips minimized client` | 2. Close and focus | **High**. `Remove` promotes the sibling. `Forget` updates history but never activates the previous window. It considers shown members even when they cannot receive focus. | Focus A, B, C in that order. Put a float above the tiles, close C, then repeat with B minimized. | Assert sibling fills the parent and `GetForegroundWindow()` becomes B, or A if B is unavailable. Closing a background client must leave focus alone. |
| Fixed — `Deep_forced_splits_redistribute_before_rounding_a_leaf_to_zero` | 3. Bounds and gaps | **High** at extreme depths. `Place` rounds a child extent to zero. [ApplyGaps](../src/HyprWin.Core/Geometry.cs) then forces a one-pixel frame. Ordinary feasible trees are covered by `WorkspacePropertyTests`. | Use a 1920 px width, force Right splits and repeatedly open next to the newest leaf until a one-pixel parent splits again. Compare the final two frames. | A deep-tree test must keep all tiled boxes positive and disjoint, respect inner and outer gaps where feasible, and reflow or float an unplaceable leaf. Also check negative origins and 150% scaling. |
| Task 3 — `client refuses a smaller slot` and `impossible minimum keeps the tiled slot by default` | 4. Minimum size | **High**. The previous behavior released the slot when Windows enforced a 1940 px window on a 1920 px display. | Enforce a feasible minimum, then one larger than the work area. Repeat with `float_on_minimum_size = true`. | Accept the size mismatch on the first attempt and keep the tile. Only the opt-in may adjust a split, retry or float and release its slot. |
| Fixed — `Readme_keys_match_the_default_bindings` | 5. README keys | **Medium**. [DefaultKeybinds](../src/HyprWin.Core/Config.cs) advertises Super+L as right. [OnKey](../src/HyprWin/Input/InputHook.cs) explicitly passes it through. `LuaConfig.IsReserved` protects the emergency keys. | Compare `msg binds` with every README row, including both directions of cycling, 0 for 10, Shift/Alt variants, reload and the optional profile. Test lock separately on a disposable machine. | A table-driven binding test should compare actual key, modifiers, command and argument to the README. Check Win+Right moves focus, Win+L only locks, and shortcuts work after unlock. Test pause and quit with default binds disabled. |
| Retest Start on Windows 10 | 6. Modifier drag | See Task 2B above. Interactive smoke checks both release orders, client button counts, shell activation and released modifiers. | Drag a float from each quadrant, center-drop and edge-drop a tile, release Win first, then repeat with a reload or target loss mid-drag. | Require the expected frame, swap or split, zero app clicks, no Start activation and a normal next click. |
| Fixed — `exact resized slot after togglefloating` and `exact resized slot after fullscreen` | 7. Restore exact slot | **High**. `ToggleFloating` calls `Untile` then re-adds at an anchor. The old path, order and split ratio are lost. Fullscreen normally retains the leaf. | Resize a three-leaf tree. Float the first leaf, focus another, then retile. Repeat with a resized master stack and with fullscreen on a tile and a float. | Compare every handle's frame and captured layout before and after, including a rapid double toggle. Existing desktop tests check that retiling occurs, not exact placement. |
| Fixed — `confirmed activation outranks pending workspace focus`, `sweep restacks scratchpad after late raise` and `late unactivated show never reverses rapid transfer` (exact IPC owners, visibility and opacity) | 8. Workspaces and scratchpad | **High**. `MoveToWorkspace` reassigns ownership and `ShowAndHide` journals before hiding. `FocusWorkspace` can choose a sticky client and `Focus` only warns on refusal. `Settle` can follow a late foreground activation. | Alternate 1/2 rapidly while moving a focused client silently, toggle the scratchpad, then let a departing client show itself without activation. Repeat with a disabled owner and modal child. | Extend smoke's rapid-switch and IPC transfer tests. After settling compare exact HWND sets in IPC and Win32, one owner per handle, foreground on the intended output, no stale opacity and no workspace switch for an unactivated show. |
| Fixed — `A_visible_displaced_workspace_returns_and_refills_the_survivor` | 9. Unplug and return | **High**. [Workspaces.Remove and FillNew](../src/HyprWin.Core/Workspaces.cs) remember nonempty workspaces. Return only considers hidden homes, so a displaced workspace selected on the surviving screen can stay there. See L2–L3. | Put a window on B, unplug B, select that workspace on A and reconnect B while it is still visible. | Extend `Unplugging_moves_workspaces_and_plugging_in_brings_them_back` without switching away first. Verify the original device, active and hidden assignments, reachability, and no duplicate visible workspace. |
| Needs me — real lock, wake and shell restart | 10. Session and shell | **High**. [Program.OnMessage](../src/HyprWin/Program.cs) handles display changes and `TaskbarCreated`, with no session lock or suspend/resume reconciliation. | Lock/unlock, sleep/wake with a dock, restart Explorer, then use both input hooks and toggle fullscreen. | Run L1, L2 and L5 in sequence. The same manager PID must retain responsive gestures, correct outputs, taskbar and restored windows. |
| Needs me — real UAC and game input | 11. Privilege, UAC, games | **High**. `Arrange` untile-on-refusal handles a failed move. `HideNow` only untiles a failed hide for grouped windows. `IsFullscreen` suppresses moves but can retain a slot. Passthrough is rule-driven. | On an authorized lab system use a higher-integrity client, interrupt a drag with a secure desktop, and enter/leave a native fullscreen game alongside two tiles. | Check no empty slot, repeated refusals, unhandled exceptions, captured game keys or stuck buttons. Verify ordinary gestures and emergency keys after return. Test explicit passthrough and the default separately. |
| Fixed — `real recovery child restores both clients`, `pause restores both` and `quit restores both` | 12. Pause, quit and death | **High**. `Release` clears hidden state after requesting show and `Restore` clears the original before checking success. [Session.Recover](../src/HyprWin/WindowManagement/Session.cs) treats accepted asynchronous placement as success. | Hide a client, stall its message pump, pause or quit, then unstall it. Repeat with forced termination during fade and during float return. | Extend the private recovery tests to verify durable pending records on refusal, eventual visibility, opacity, unchanged current placement and a successful subsequent manual move. Include L8. |

## Lessons from other window managers

**Fixed — `and the space of the bar is free again` on build 20348**. For contract 12, enable a 30 px bar,
force-terminate the fixture manager and sample the work-area top. All ten runs restored
the hidden clients but missed the original 8 s deadline for reclaiming the strip. The
second run confirmed that waiting 65 s was insufficient. A [diagnostic run](https://github.com/masthierryi/hyprwin/actions/runs/52199494445)
failed the added live-bar control in 10/10 Server 2022 jobs. An unregistered appbar query
returned 0 even while the bar was present, so it was discarded. In the original baseline, only on build 20348, retaining exactly the previous reserved area immediately
after a kill was a CI warning. All builds require the actual bar to disappear, each recovered
window to move into the former strip and back, one correctly sized bar at the original edge
on restart and the exact original work area on quit. The current test also requires the original work area before restart on every build.

| Part A status and regression check | Lesson | Evidence and severity | Reproduction | Test that establishes success |
| --- | --- | --- | --- | --- |
| Fixed — `raw input triggers hook repair` | L1. Silent hook removal | **High**. `InputHook` installs once at startup. It queries targets, samples modifiers and sends input within callbacks. No independent missed-input detector or automatic reinstall exists. | In a test harness drop either hook while the manager runs, including during a held chord. Resume input after lock. | Use an independent input signal and observe one reinstall, cleared held state, one dispatch per chord and no duplicate hooks. Time the callback with a stalled client. |
| Fixed — `stable removal migrates once` | L2. False display events | **High**. `OnDisplayChange` immediately reconciles every snapshot. `UpdateOutputs` ignores empty enumerations but accepts partial ones. | Feed A+B, A, empty, B, A+B around suspend/resume. Then hold a real A-only topology. | A deterministic fake clock/topology test should preserve homes during churn and migrate once after a stable removal. Confirm with a dock wake. |
| Fixed — `Hidden_home_tracks_monitor_id_across_name_exchange` | L3. Monitor identity | **High**. `UpdateOutputs` and `Session.Displays` key on `MONITORINFO.Device`, a display name. No physical identity or second verification precedes migration. | Reconnect two devices in the opposite order with display names exchanged. Repeat with a reused monitor handle. | Test a topology provider with persistent IDs, new names and transient duplicate names. Each workspace must follow the correct physical device after verification and restart. |
| Fixed — `rapid switch never claims a missed withdrawal` and `sweep drops dead and tray but preserves minimized` | L4. Missing events | **High**. `Sync` checks liveness, but `Settle` is one-shot. An invisible live window is suspended indefinitely. No periodic sweep exists. | Suppress destroy/hide delivery after settling. Destroy one fixture, hide one to tray and minimize one. Leave another hidden by HyprWin. | With no further input the dead slot must disappear and the tray client's space must be reusable. Preserve minimized, cloaked and manager-hidden state. Restore without duplicate leaves. |
| Fixed — `reconnect and reinitialize taskbar` | L5. Stale shell COM | **Medium**. `TaskbarCreated` reopens bar and tray. [Taskbar.List](../src/HyprWin/Win32/Taskbar.cs) caches one lazy COM instance, including failed initialization. | Toggle fullscreen once, restart Explorer, then repeat five times with and without a bar. | Simulate a disconnected taskbar interface. Require a new initialized instance and successful marking. Manually verify fullscreen covers the taskbar and leaving restores it. |
| Needs me — delayed foreground event | L6. Stale focus events | **Covered**. `OnWinEvent` compares the event HWND to `GetForegroundWindow()` before calling `OnForeground`. | Deliver a delayed foreground event for A after B becomes foreground. | Verify B keeps history, active border, input policy and IPC focus. A must not emit another focus event or change workspace. |
| Fixed — `WindowClassifierTests.Classifies` and `palette hides with owner` | L7. Popups | **Medium**. [WindowClassifier](../src/HyprWin.Core/WindowClassifier.cs) protects shell/tool/no-activate surfaces and floats owned dialogs. A titled, unowned, resizable popup can still tile. | Open an owned dialog, a tool palette, and an unowned titled `WS_POPUP | WS_THICKFRAME` transient above a normal tile. | Add the transient to `WindowClassifierTests.Classifies`. No transient may take a slot by default. Check ordinary resizable main windows and explicit safe rules separately. |
| Fixed — `queued restore stays journaled` and `recovery checks identity and keeps current placement` | L8. Restart repair | **High**. Startup and the child watchdog call `Session.Recover`. HWND, PID and class are checked, but the journal can be cleared before queued work completes. The float-return placement may exist only on `Motion`. | In a disposable fixture stop both processes with a hidden and a translucent client, then restart or use `--restore`. Include an unavailable client and a mismatched identity. | Test recovery twice. Matching clients must become visible, movable and opaque, mismatches must remain untouched, and unresolved work must survive until verified. Also kill only the manager to exercise the real recovery child. |

## Motion and responsiveness

At the baseline the ghost animator was absent. [FrameClock](../src/HyprWin/Rendering/FrameClock.cs) posts ticks
to the manager and `StepMotion` moves real windows. The following checks describe the outstanding
design requirements. They are not product changes or claims of measured hardware behavior.

| Part A status and regression check | Gap and severity | Reproduction | Proof required |
| --- | --- | --- | --- |
| Fixed — `live swap moves real client just once` and `registered ghost hides only its source` | **Medium**. No per-monitor live thumbnail host or `NonRudeHWND` setup. | Animate concurrent swaps on two displays while clicking through the moving image. | Trace one layered, transparent, no-activate, tool, topmost host per monitor, property set before first show, real client hidden during motion and moved once. Confirm shell and input behavior. |
| Profiled on Windows 10 19045 with `--profile-motion` | Four swaps and one resize per run with borders. First moving thumbnail updates took 13.83–31.32 ms in three warm runs. Each source moved once. The fixture's resize paint preceded reveal by 12.64–13.62 ms. Swaps produced no paint. Unregistration followed reveal by 0.02–1.04 ms. | The first moving border draw allocated 48 bytes in a cold pass. After two warm swaps, 100–101 manager ticks and 174–176 visual ticks per run allocated zero managed bytes in the 80–400 ms sampling interval. 120 preview updates during reversal allocated zero. | Idle thumbnail count was zero. These measurements cover DWM submission, native messages and managed tick bodies, excluding command setup and teardown. They cannot measure scanout, GPU allocation or a real app's paint latency. Check mixed-DPI video separately. |
| Needs me — mixed-DPI recording | **Medium check**. Scaling and drag coverage. `TrackGesture` and `MoveToTarget` directly resize clients. | Record four marked corners at 100/125/150/200% DPI. Drag-resize a client that repaints slowly and cross the display boundary. | Inspect the recording frame by frame for clipping, stretching outside the intended bounds, uncovered stale regions and final alignment. |
| Fixed — `lost frames expire independently and restore source`, `thumbnail refusal falls back` and `idle registered thumbnails zero` | **High**. Landing, fallback and cleanup require independent verification. `StepFade` can wait for a pending layer without a deadline. | Stall one of two animating clients, refuse hiding or registration, destroy another mid-flight, then pause and quit. | Other motions finish on time. Each stalled motion times out, the real client is restored or moved directly, no closing animation runs, zero registered thumbnails and no stranded overlays remain at idle. |
| Fixed — `Spring_preserves_velocity_and_position_on_reversal` | **Medium**. `StartMotion` resets time and carries no velocity. [Defaults](../src/HyprWin.Core/Config.cs) use 250 ms for windows and 160 ms from 94% for open. | Reverse a move and resize at several sampled times. Capture an open and the first frame after reversal. | Check position and velocity continuity against a spring with mass 1, stiffness 238.12 and damping 24.21. Opening starts centered at 87%. |
| Fixed — `Default_workspace_fades_and_border_color_follow_the_configured_curves` | **Low**. Workspace default is 200 ms with easeOutQuint and a tenth-width slide. Border color takes 250 ms. | Sample default workspace transitions, optional slide and focus changes. | Assert 194 ms fade with cubic Bézier (0.5, 0.5), (0.75, 1), optional full-width clipped slide, and 539 ms border color with (0.23, 1), (0.32, 1). |
| Fixed — `client pump stalled` and `layer cleanup after unstall` | **High**. [Layered](../src/HyprWin/Win32/Layered.cs) uses potentially blocking style changes. Workers normally isolate them, but recovery calls removal directly and `Stop` waits up to two seconds. | Stall a layered test client during recovery and stop. Probe the other client and IPC. | Verify no cross-process wait on the state thread, bounded teardown and a retryable journal for the stalled client. |
