# Camplay — project brief and coding instructions

Last updated: 2026-11-26.

## Purpose and source of truth

Build a simple desktop webcam manager with a PNGTuber mode for the owner's art streams in OBS Studio. The character is the owner's furry OC, represented by existing drawings.

This file preserves the planning conversation for future coding chats. Read it before planning or changing the application. Treat confirmed requirements as the source of truth; distinguish them from proposals and unresolved decisions below. Later explicit user instructions take precedence, and this file should be updated when the user changes the requirements.

The owner authorized implementation after the planning handoff. The first Windows build is available in `dist/Camplay`. See `README.md` for setup, build, and diagnostic commands.

The current implementation uses .NET 10 WPF, native Media Foundation webcam capture, WASAPI microphone levels, and a DirectShow capture filter named **Camplay Virtual Camera**. It sends 1280 × 720 RGB at 30 fps. The output flattens transparency onto the selected background. Webcam opacity blends with that background, and OBS can key out the green or blue preset. These are first-version implementation decisions. The original open questions below provide planning context.

The first build was registered on the development Windows machine. OBS Studio 33.0.3 enumerated the camera and received both diagnostic patterns through one capture source. The DirectShow probe also checked orientation and the stale-feed fallback. An available USB microphone yielded live level readings. The owner's actual artwork and physical webcam still need a stream setup check.

## Confirmed product requirements

### Two mutually exclusive modes

- **Webcam mode:** show the user's physical webcam with appearance adjustments.
- **Avatar mode:** show the user's artwork, switching images in response to microphone volume.
- The user switches between these modes; a simultaneous webcam-and-avatar composition is outside the agreed first-version scope.
- Each mode has its own size and position. Switching away and back must preserve that mode's framing during use.
- Both modes feed the same application output, so changing modes does not require changing the source in OBS.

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
- The initial three images are a starting use case, not a reason to scatter fixed image paths through the code.
- Make sensitivity and state switching understandable and easy to configure.

### OBS integration: virtual camera is required

The required user workflow is:

1. Open the application and configure the webcam or avatar.
2. In OBS Studio, add a **Video Capture Device** source.
3. Open that source's **Device** dropdown and choose this application's virtual camera.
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
- Keyboard shortcuts and additional custom image triggers are optional extensions, not requirements for the first working version.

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
- [ ] State changes are stable around thresholds and short pauses.
- [ ] Webcam and avatar have independent size and position, preserved when switching modes.
- [ ] The installed/configured virtual camera appears in OBS under **Video Capture Device → Device**.
- [ ] Selecting it displays the application's rendered output.
- [ ] Switching modes updates that same OBS source without requiring a source/device change.
- [ ] Both modes render correctly within the chosen shared output format, without accidental stretching or unexplained clipping.
- [ ] Missing assets, device loss, and output failures produce useful errors and predictable output behavior.
- [ ] Setup documentation explains any required installation, registration, permissions, and removal steps.

Use focused automated tests for meaningful state/processing logic and actual device/OBS checks for integration. Mocks alone cannot establish virtual camera compatibility. Report any hardware or manual verification that remains outstanding.

## gstack browsing instructions

Use the `/browse` skill from gstack for all web browsing. Read its `SKILL.md` before using it. Never use `mcp__claude-in-chrome__*` tools.

Available gstack skills supplied by the user:

`/office-hours`, `/plan-ceo-review`, `/plan-eng-review`, `/plan-design-review`, `/design-consultation`, `/design-shotgun`, `/design-html`, `/review`, `/ship`, `/land-and-deploy`, `/canary`, `/benchmark`, `/browse`, `/connect-chrome`, `/qa`, `/qa-only`, `/design-review`, `/setup-browser-cookies`, `/setup-deploy`, `/setup-gbrain`, `/retro`, `/investigate`, `/document-release`, `/document-generate`, `/codex`, `/cso`, `/autoplan`, `/plan-devex-review`, `/devex-review`, `/careful`, `/freeze`, `/guard`, `/unfreeze`, `/gstack-upgrade`, `/learn`.

Apply relevant skills according to their instructions and actual availability. This list does not assert that every listed skill or tool is installed in a future coding environment.
