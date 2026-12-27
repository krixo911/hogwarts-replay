# Hogwarts Legacy · Replay player

A Windows x64 player for an authorized video replay session. The executable is **Hogwarts Legacy.exe**. Its product identity is **Hogwarts Legacy Replay Lab**. It plays a YouTube video and tags the local session as a replay. It does not interact with the installed game.

## Open the app

1. Download the standalone EXE or extract the portable ZIP. Keep it in its own folder outside the game installation.
2. Double-click **Hogwarts Legacy.exe**. No compiler or .NET installation is required. Use an internet connection for YouTube.
3. Close the playback window with **Alt+F4** or the taskbar. Each new launch requests [the same video at 01:00:00](https://www.youtube.com/watch?v=JHMHaIYK3ik&t=3600s). A second launch while the player is open is ignored.

To make a desktop shortcut, right-click the EXE and choose **Send to → Desktop (create shortcut)**. On Windows 11 choose **Show more options** first. The optional `--shortcut` switch creates a separate replay shortcut without replacing an existing shortcut.

### Playback

Brave is preferred when installed in its usual Windows location. Only a dedicated app window is requested. Your browser controls sign-in, cookies, consent, site permissions and Shields. The app does not copy browser data or change Shields. A temporary web server listens exclusively on the loopback interface with a random local path for this session. No server is exposed to the local network.

The player first requests the official YouTube iframe, 3600 seconds, audible autoplay, hidden controls and captions off. The actual seek can be slightly early because of video keyframes. YouTube chooses streaming quality based on the source, display, device and connection. Use a 1080p or higher display for the intended experience. The app does not claim a measured frame rate.

When the embedded player is restricted or the browser prevents automatic playback, the app can open the official YouTube watch page. The watch page keeps its own controls, language, caption settings and consent or sign-in screens. English full-screen controls are supported on a best-effort basis through Windows accessibility. On a browser that requires interaction, click the video or use the YouTube full-screen control. If captions remain enabled, use YouTube's **CC** control. Permanently embedded subtitles cannot be removed. For an ad-free viewing entitlement, use your eligible signed-in YouTube Premium account. Web playback may still include creator sponsorships. No ad filter is built into this app.

While using the embedded player, the watchdog allows buffering, retries stalled playback at the in-memory position with capped delays, and ends the session on the player's end event. Playback on the official watch page depends on browser recovery, accessible player controls and the account's autoplay setting. If that page cannot signal the end, close it manually. Close any sign-in or consent prompt yourself. No video or audio is downloaded into the package.

If a fresh Brave profile shows its own product analytics notice, review the choice in Brave. The app leaves your browser preferences alone. The Windows test runner uses its own disposable browser profile and independently opts out of analytics there.

The built-in player uses the Microsoft WebView2 Runtime with a separate local profile. The EXE includes Microsoft's signed Evergreen bootstrapper and checks for the runtime before launching that engine. A missing runtime can be installed with your approval. This path is also available by setting `native` to true in the optional configuration. Neither browser requires developer tools. Only the active playback thread requests that Windows stay awake. Closing the app releases the request. Your power plan is unchanged.

## Authorized recorder testing

The real game process, installation, saved games and input devices are untouched. For ordinary capture, choose the dedicated Brave playback window in your recorder's **Window Capture** selector. For a stable EXE-based target, use the native mode and select the window **Hogwarts Legacy** owned by **Hogwarts Legacy.exe**. Other recorders require their own documented interface for automatic start and stop.

The optional adapter targets [OBS Studio with obs-websocket v5](https://github.com/obsproject/obs-websocket/blob/master/docs/generated/protocol.md). It only connects to the local machine when explicitly enabled.

1. Copy `replay.example.json` to `replay.json` beside the EXE. Change `authorizedTesting` to true. Set `native` to true, run the player once and use the native window as the source for the next step.
2. In OBS create a scene named **Hogwarts Legacy Replay**. Add a single visible **Window Capture** source called **Replay Window** targeting **Hogwarts Legacy.exe**. Match the exact title. Configure capture audio as needed, and check that unrelated desktop audio and microphones are off. Close the player.
3. Select the scene, enable the OBS WebSocket server, and keep authentication on. The adapter reads the password from the optional process environment variable `REPLAY_OBS_PASSWORD`. Never store a password in the JSON file or the repository. Leave OBS open with recording stopped.
4. Set `recordObs` to true and reopen the EXE. OBS mode forces the native rendering path. The adapter checks the active scene and target before asking OBS to record. It does not take over an existing recording. On normal close, wait for OBS to finish writing. Check the session log for `obs_finalized` and the output path. An interrupted connection, forced termination or loss of power can require manual recovery in OBS.

### Optional test data

Set both `authorizedTesting` and `simulateWasd` to true to generate time-stamped internal W, A, S and D test events. The seed fixes the sequence. Down and up duration bounds are milliseconds, 40–60000 inclusive, with each minimum at most its maximum. These events are written only to the replay session log. They do not press keys, send input to the game or manufacture interactive gameplay. Both features are off by default.

Sessions are stored in `%LOCALAPPDATA%\ReplayLab\HogwartsLegacy\Sessions`. A JSONL entry records the replay identity, time and player status. Optional recorder events may include local output paths. Keep these logs private. The player never reads a previous session to resume after closing.

## Distribution and tests

The ZIP contains the same x64 EXE, optional settings example, source and build files, test results, dependency notices and SHA-256. Check **Test report.txt** for the actual scope of verification. This independent utility is unsigned. Windows may display an unknown-publisher warning. Verify the download and checksum before opening.

Builds run in GitHub Actions on Windows Server 2025 with the .NET 10 SDK. The project, original icon generator, versioned dependencies and automated Windows tests are included under Source. The workflow lives in `.github/workflows/windows.yml`. The main tests use a local moving pattern and a generated audio test signal. A separate probe requests the actual YouTube video. Check the report for any sign-in restrictions. The test browser is downloaded into the temporary CI machine and checked against its pinned digest. Brave and the video itself are not redistributed.

[YouTube player parameters](https://developers.google.com/youtube/player_parameters) · [Player events and errors](https://developers.google.com/youtube/iframe_api_reference) · [Microsoft WebView2 distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)
