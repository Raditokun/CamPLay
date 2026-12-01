# Camplay — project brief and coding instructions

Last updated: 2026-11-26.

## Purpose and source of truth

Build a simple desktop webcam manager with a PNGTuber mode for the owner's art streams in OBS Studio. The character is the owner's furry OC, represented by existing drawings.

This file preserves the planning conversation for future coding chats. Read it before planning or changing the application. Treat confirmed requirements as the source of truth; distinguish them from proposals and unresolved decisions below. Later explicit user instructions take precedence, and this file should be updated when the user changes the requirements.

The owner authorized implementation after the planning handoff. The Windows build is available in `dist/Camplay`. Keep `README.md` short and focused on what Camplay does and how to use it. Keep build and diagnostic commands here.

The current implementation uses .NET 10 WPF, native Media Foundation webcam capture, WASAPI microphone levels, and a DirectShow capture filter named **Camplay Virtual Camera**. It sends 1280 × 720 RGB at 30 fps. The output flattens transparency onto the selected background. Webcam opacity blends with that background, and OBS can key out the green or blue preset. These are first-version implementation decisions. The original open questions below provide planning context.

The first build was registered on the development Windows machine. OBS Studio 33.0.3 enumerated the camera and received both diagnostic patterns through one capture source. The DirectShow probe also checked orientation and the stale-feed fallback. An available USB microphone yielded live level readings. The owner's actual artwork and physical webcam still need a stream setup check.

## Confirmed product requirements

### Independent output tabs

- Camplay can run multiple outputs at once. Each tab keeps its own mode, framing, inputs, artwork, and settings, and continues publishing while another tab is selected.
- The first tab preserves the original setup and **Camplay Virtual Camera** identity. Each added tab registers a distinct Windows capture device such as **Camplay 2** or **Camplay 3**. Its persistent ID routes it to that tab's frames.
- Users can rename the tabs. Keep the corresponding OBS device names and identities stable when tab labels change. Tab selection is an editing action and must not interrupt the other feeds.
- Register new cameras for the current Windows user without administrator approval. Preserve older system-wide registrations and their OBS identities. Removing or repairing an older system-wide entry may require administrator approval. Run OBS normally to use cameras registered for the current user.

### Two mutually exclusive modes per tab

- **Webcam mode:** show the user's physical webcam with appearance adjustments.
- **Avatar mode:** show the user's artwork, switching images in response to microphone volume and configured keyboard or mouse bindings.
- One tab shows either mode. Separate tabs may publish webcam and avatar concurrently as separate OBS sources.
- Each mode has its own size and position. Switching away and back must preserve that mode's framing during use.
- Both modes within a tab feed its own output, so changing its mode does not require changing that source in OBS.

### Webcam mode

- Let the user choose and preview their webcam.
- Provide an opacity adjustment and basic color adjustments to make the camera image look attractive.
- Brightness, contrast, and saturation are reasonable proposed controls; the exact controls and ranges have not been approved.
- FPS adjustment is not a first-version priority. The user specifically emphasized appearance rather than FPS controls.
- Apply adjustments to the actual outgoing image as well as the preview.

### Avatar mode

- Let the user import existing artwork and bind images to voice conditions.
- Support the user's initial three drawings:

  | Voice condition | Intended artwork |
  | --- | --- |
  | Quiet / not speaking | Idle drawing, looking toward the camera |
  | Normal speech | Drawing with an open mouth |
  | Very loud speech | Another expressive drawing, such as the hand-moving pose |

- The user chooses which drawing belongs to each condition; do not infer an image's meaning from its filename or appearance.
- Use microphone volume to drive these states. Speech recognition, word recognition, facial tracking, and lip tracking are not required.
- Keep Idle, Talking, and Loud as starter entries, preserving saved images and thresholds. Let users add, edit, test, and remove custom artwork without touching the original image files.
- Use **Edit** for both starter and custom artwork. Let users change the display name and image without renaming the file. Idle stays the fallback. Talking and Loud thresholds can be edited in their dialogs.
- Each custom image can use an adjustable microphone threshold in dBFS, a keyboard key or shortcut, or a mouse button. The highest reached mic threshold wins, with a short hold before falling back to a lower threshold or Idle.
- Keyboard and mouse bindings work while Camplay is in the background. By default the image is visible while the input is held. **Stay on until pressed again** enables toggle behavior instead.
- An active held pose takes priority over a toggled pose, followed by the current mic pose. The newest overlapping hold wins and releases back to an earlier hold or toggle. A new toggle replaces the old one. Camplay observes configured input locally and leaves it available to the active app.
- Make sensitivity and state switching understandable and easy to configure.

### OBS integration: virtual camera is required

The required user workflow is:

1. Open the application and configure the webcam or avatar in a tab. Add another tab to configure a separate camera feed.
2. In OBS Studio, add a **Video Capture Device** source.
3. Open that source's **Device** dropdown and choose the camera named for the desired output. Add another **Video Capture Device** source to use a second tab at the same time.
4. See the application's selected mode, appearance, and framing in OBS.
5. Switch modes in the application while continuing to use the same OBS device/source.

Actual discovery and operation as a virtual camera are core requirements. An application preview alone does not satisfy this feature. Window capture, screen capture, a browser source, or a prerecorded video cannot silently substitute for the requested device workflow.

## Proposed usability behavior

These are implementation proposals, not additional user-approved scope. Prefer simple solutions and explain material tradeoffs.

- An obvious Webcam / Avatar mode switch.
- A microphone selector and live volume meter.
- Separate adjustable thresholds for talking and loud states.
- State priority: loud overrides talking; talking overrides idle.
- A short hold/release interval or hysteresis to prevent flickering at thresholds and during brief pauses. Exact timing and defaults remain open.
- Image previews and a way to test each state without shouting repeatedly.
- Preserve source image proportions and support aligning differently sized drawings so state changes do not unexpectedly shift the character.
- A common output canvas, with independent framing settings for each mode.
- Save useful configuration between launches. The settings format, storage location, and exact persistence behavior remain to be designed.

## Unresolved decisions and feasibility checks

Resolve these at the appropriate implementation stage. Do not present assumptions as confirmed user decisions or stop for every routine engineering choice.

1. **Target operating system:** Windows is the working assumption because the current development workspace is on Windows. The user confirmed OBS Studio but did not explicitly confirm the deployment OS. Confirm the target before committing to platform-specific packaging or camera installation.
2. **Application name:** Camplay is the workspace/project label. The final display name and virtual camera device name have not been approved.
3. **Technology stack:** no language, UI toolkit, framework, camera library, audio library, or virtual camera backend has been selected.
4. **Virtual camera feasibility:** verify a supported integration route and its redistribution/license terms, installation steps, permissions, supported OS versions, and behavior with OBS. Do not invent SDK capabilities or claim a device exists before testing it.
5. **Transparency and opacity:** clarify whether the user expects a transparent background over their stream, a faded camera image, or both. Do not assume the chosen virtual camera path transports alpha. Verify how opacity/backgrounds reach OBS before promising that behavior. If a limitation conflicts with the requested workflow, explain it and get a decision on the concrete tradeoff.
6. **Output format:** resolution, aspect ratio, frame rate, background behavior, and scaling/cropping policy are not yet chosen. Keep both modes compatible with the selected output format.
7. **Camera ownership and lifecycle:** verify physical camera access, microphone access, switching behavior, and what OBS receives when the app stops producing frames.
8. **Artwork:** no image assets have been supplied. Do not generate replacement OC art unless requested. Use clearly identified temporary assets only when needed for development.
9. **Distribution:** installer versus portable application and virtual camera registration/removal remain open.

## Explicit first-version exclusions

- Live2D integration, rigging, or face tracking.
- 3D avatars or motion capture.
- Generating or redesigning the user's character artwork.
- A full streaming suite, scene editor, video editor, or OBS replacement.
- Accounts, cloud synchronization, subscriptions, or an online backend.
- Sending camera images or microphone audio to external services without an explicit requirement and authorization.

Live2D and 3D are possible future additions only. Do not build speculative infrastructure for them now.

## Instructions for the coding chat

- Inspect the actual repository and applicable instructions before editing. If code now exists, understand it rather than assuming the empty-workspace handoff still applies.
- Begin with a short implementation plan and identify assumptions that materially affect the user experience or virtual camera feasibility.
- Address virtual camera feasibility early. A polished UI does not resolve whether OBS can select the device.
- Keep the first version focused on the confirmed workflow. Avoid unrelated refactors, features, or dependencies.
- Use maintainable boundaries between device input, voice-state selection, rendering, UI/settings, and virtual camera output, without building an unnecessary plugin framework.
- Keep routine runtime image and volume processing local. Volume detection does not require storing speech recordings.
- Handle unavailable/disconnected devices, microphone failure, invalid images, and virtual camera initialization errors visibly. Do not leave stale output or claim success while a subsystem has failed.
- Make routine reversible engineering choices autonomously. Ask only when a missing decision materially changes scope, installation, compatibility, or the promised behavior.
- Do not silently downgrade the virtual camera requirement. If the selected approach fails, investigate and report the concrete limitation and available alternatives.
- Preserve user artwork and unrelated files. Do not overwrite assets, reset repository changes, or remove working functionality without authorization.
- Never claim an implementation, build, test, OBS integration, or platform support was verified without actual evidence. Clearly separate implemented, tested, and still unverified behavior.
- Update this document when requirements are explicitly changed. Record implementation/setup details in suitable project documentation as the application takes shape.

## Acceptance checklist for the first working version

Use these as outcome checks, not a claim that any checks have already passed.

- [ ] The app can select and display a physical webcam.
- [ ] Supported appearance controls affect both the preview and outgoing video; opacity behavior is explicitly defined and checked in OBS.
- [ ] The user can assign their three drawings to idle, talking, and loud conditions.
- [ ] Live microphone input selects the expected artwork at adjustable thresholds, with loud taking priority over normal speech.
- [ ] Users can add images with their own mic thresholds, held mouse buttons, and toggled keyboard shortcuts. Releasing a held button restores the active toggle or current mic pose.
- [ ] State changes are stable around thresholds and short pauses.
- [ ] Webcam and avatar have independent size and position, preserved when switching modes.
- [ ] The installed/configured virtual camera appears in OBS under **Video Capture Device → Device**.
- [ ] Selecting it displays the application's rendered output.
- [ ] Switching modes updates that same OBS source without requiring a source/device change.
- [ ] OBS opens two Camplay devices at once and receives distinct frames. Selecting or renaming one tab keeps both feeds going with the same device identities.
- [ ] Both modes render correctly within the chosen shared output format, without accidental stretching or unexplained clipping.
- [ ] Missing assets, device loss, and output failures produce useful errors and predictable output behavior.
- [ ] Setup documentation explains any required installation, registration, permissions, and removal steps.

Use focused automated tests for meaningful state/processing logic and actual device/OBS checks for integration. Mocks alone cannot establish virtual camera compatibility. Report any hardware or manual verification that remains outstanding.

## Build and diagnostics

- Build on Windows with the .NET 10 SDK, Visual Studio 2022 or newer with Desktop development with C++, and CMake. Run `powershell -ExecutionPolicy Bypass -File .\Build.ps1` to package the app in `dist\Camplay`.
- Run `dotnet run --project tools/ArtworkChecks` for artwork triggers, settings compatibility, and tab identity. Run `tools\Test-PortableCamplay.ps1` after packaging to verify device discovery from a standalone copy of the executable.
- With Camplay closed, run `.build\native\Release\CameraProbe.exe .build\native\Release\CamplayCamera.dll` to test the filter directly. Use `--registered` in place of the DLL path to test the installed camera. To test the packaged producer, run `Camplay.exe --camera-test` and immediately run the probe with `--external --registered`.
- Close OBS before unregistering cameras with `dist\Camplay\Remove-VirtualCamera.cmd`. Older system-wide camera registrations may require administrator approval.

## gstack browsing instructions

Use the `/browse` skill from gstack for all web browsing. Read its `SKILL.md` before using it. Never use `mcp__claude-in-chrome__*` tools.

Available gstack skills supplied by the user:

`/office-hours`, `/plan-ceo-review`, `/plan-eng-review`, `/plan-design-review`, `/design-consultation`, `/design-shotgun`, `/design-html`, `/review`, `/ship`, `/land-and-deploy`, `/canary`, `/benchmark`, `/browse`, `/connect-chrome`, `/qa`, `/qa-only`, `/design-review`, `/setup-browser-cookies`, `/setup-deploy`, `/setup-gbrain`, `/retro`, `/investigate`, `/document-release`, `/document-generate`, `/codex`, `/cso`, `/autoplan`, `/plan-devex-review`, `/devex-review`, `/careful`, `/freeze`, `/guard`, `/unfreeze`, `/gstack-upgrade`, `/learn`.

Apply relevant skills according to their instructions and actual availability. This list does not assert that every listed skill or tool is installed in a future coding environment.

## Permanent performance requirements

- Keep Camplay light enough to run beside OBS Studio and games. Use a Release build to measure material changes under comparable workloads, and report the workload, hardware, sampling interval, and metric definitions. Treat a private working set of roughly 75–100 MB for an empty editor, idle CPU below 1%, and minimal CPU use for a minimized static avatar as targets.
- Keep every active output available while switching tabs, hiding the editor, or minimizing Camplay. Preserve each camera's device identity, RGB32 output at 1280 × 720 and 30 fps, frame pacing, image quality, and microphone and global input behavior.
- Reuse frame storage and publish changed pixels. Keep frame handoff and image caches bounded. Avoid repeated decoding and avoid preview, device, animation, and status work when the editor or mode does not need it. Release resources when their last active user leaves.
- Compare startup, an empty editor, static and changing artwork, live webcam, one and multiple OBS sources, minimized operation, and repeated tab creation and removal. Record private working set and private bytes, managed heap and allocation rate, GC, CPU, GPU, frame cadence and latency, threads, handles, and disk activity where practical. Measure OBS separately to account for the native filter and downstream capture work.
- Verify device discovery and frame delivery through actual OBS Studio. Use extended runs of at least 60 minutes when possible and look for resource growth as well as successful output. Report unavailable hardware and counters, failed or skipped checks, and results that vary enough to prevent a conclusion.
- Keep the hot paths local and avoid forced GC or artificial working-set trimming. Evaluate accelerator use and extra dependencies against measured end-to-end results on the existing output workload.
