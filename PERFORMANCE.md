# Camplay performance audit

The comparison uses the Windows 11 x64 Release builds from `af4a6b1` (before) and `211a056` (after). The test system had a Ryzen 5 5600G with 12 logical processors, 16 GB of RAM, and a GeForce RTX 2060. The main integration run used OBS Studio 33.0.3, the Realtek recording endpoint and generated PNG fixtures. The webcam workload used the available DroidCam Media Foundation endpoint.

## Bottlenecks and changes

1. **Webcam bitmap churn.** The old capture path created and froze a fresh WPF bitmap for each source frame. The webcam run showed frequent full collections despite low managed allocation rates, consistent with the unmanaged bitmap payloads adding GC memory pressure. Two capture buffers now hand off the latest completed frame to a reusable WPF bitmap. Multiple tabs reading the same input share that bitmap. A neutral, full-frame 720p BGR32 input can go directly to preview and output. Framing, opacity and color adjustments still use the compositor.
2. **Duplicate artwork, preview and frame storage.** Four tabs with the same files previously loaded their own artwork and allocated their own preview and output staging buffers. Concurrent users of a file now share the frozen decode through a bounded weak cache. Editor thumbnails use separate small bitmaps. Preview storage is allocated for the visible editor and released when it is hidden. The renderer copies composed pixels directly to the existing shared memory layout, and it can write a plain background without creating a render target. The artwork decoder retains its existing working-size cap.
3. **Recurring editor and publisher work.** An unchanged avatar already reused its last rendered image. The old loop still updated controls and touched the shared-memory mutex every 30 ms for each tab. Hidden editors now skip preview and meter painting while their outputs and active triggers keep running. Visible status updates are throttled and a static output sends a liveness update on a roughly 250 ms cadence. The DirectShow filter continues delivering frames with the existing 30 fps clock and timestamps.
4. **Startup and device work.** Tab editors share device enumeration results and keep the existing shared capture sessions. Webcam tabs defer avatar artwork and release the artwork when leaving Avatar mode. An unchanged, complete saved workspace can open and close without rewriting its settings.

The capture-only trial reduced full collections from about 15 per second to zero during steady state. CPU in that trial remained around 6–7%. A separate experiment that attached the mutable render target directly to the preview raised webcam private commit to about 1.09 GB in its trial. The final build uses a separate reusable preview bitmap for composed output. The neutral webcam shortcut delivered the larger CPU savings in the complete comparison.

## Measurement method

- The short application tests used isolated settings and shared-memory names so the test runs could coexist with the OBS soak. Both versions used the same WPF timing hook and synthetic 2048 × 2048 images. They loaded no saved user artwork. Two trials per scenario used alternating before and after blocks, 18 seconds per launch, and approximately one-second samples. Steady-state averages exclude the first four seconds and shutdown.
- The empty-editor test used an unconsumed default output with no artwork. The static test loaded three poses, with thresholds set high enough to keep the idle pose. The switching test stepped through those same poses about ten times per second. The multi-tab test used four outputs referencing the same files to exercise sharing, and the churn test repeatedly added, selected and removed a test tab through the WPF host.
- Private working set is resident private process memory. Private bytes is process-private committed memory and includes managed and native allocations. The managed values are runtime heap estimates, last-GC large-object heap size, allocated-byte deltas and collection counts. CPU is percent of the 12-logical-processor system. GPU is the busiest Windows GPU Engine instance for that process, in percent. Memory and allocation rates use decimal MB.
- Startup is process creation to WPF's first `ContentRendered` event. These are warm launches. OS process I/O includes the benchmark logger and device activity. A separate complete-settings fixture checked whether opening and closing wrote `outputs.json`.
- OBS resource samples include the installed Win-DShow capture plug-in and Camplay's native DirectShow filter. Comparing the same scene with zero, one and two sources estimates the in-process cost of the capture path. The native timing probe independently reads graph sample timestamps and records arrival and artwork changes using the Windows performance counter.

## Release benchmark

Each cell shows the mean before and after. The reported 101.2 MB falls near the independently measured empty-editor baseline of 92.1 MB. The visible baseline averaged 2.16% CPU in this workload. The workload behind the original 0.1% reading was unspecified.

| Camplay workload | Private working set, MB | Private bytes, MB | CPU, % | GPU engine, % |
| --- | ---: | ---: | ---: | ---: |
| Empty editor | 92.1 → 74.9 | 152.1 → 130.6 | 2.16 → 1.23 | 2.73 → 1.01 |
| Static artwork | 162.1 → 155.1 | 273.9 → 216.8 | 2.04 → 1.34 | 2.39 → 0.55 |
| Switching artwork | 197.5 → 194.9 | 308.2 → 256.0 | 3.48 → 2.42 | 4.23 → 2.42 |
| Webcam, neutral 720p | 153.4 → 92.9 | 211.3 → 151.8 | 6.64 → 1.78 | 3.46 → 4.82 |
| Webcam, adjusted | 163.4 → 112.4 | 223.5 → 172.2 | 7.15 → 6.22 | 2.50 → 2.82 |
| Minimized static artwork | 175.0 → 139.5 | 284.7 → 194.0 | 1.75 → 0.04 | 0.00 → 0.00 |
| Four tabs sharing artwork | 410.0 → 165.9 | 522.1 → 226.6 | 2.40 → 1.34 | 2.66 → 0.66 |
| Tab creation and removal | 306.7 → 203.3 | 607.1 → 273.4 | 6.88 → 4.13 | 5.68 → 1.71 |

| Camplay workload | Managed heap, MB | Last-GC LOH, MB | Allocated, MB/s | Gen 0 / 1 / 2 collections per second | Threads | Handles |
| --- | ---: | ---: | ---: | --- | ---: | ---: |
| Empty editor | 12.0 → 7.9 | 4.2 → 0.5 | 9.190 → 3.451 | 1.16 / 0.12 / 0.04 → 0.36 / 0 / 0 | 35.7 → 34.7 | 1080 → 1068 |
| Static artwork | 11.4 → 8.4 | 4.2 → 0.5 | 8.210 → 2.173 | 0.96 / 0.08 / 0 → 0.28 / 0.04 / 0 | 34.7 → 35.7 | 1075 → 1078 |
| Switching artwork | 11.4 → 7.0 | 4.2 → 0.5 | 8.032 → 2.226 | 0.96 / 0.08 / 0 → 0.29 / 0.04 / 0 | 34.7 → 35.7 | 1076 → 1079 |
| Webcam, neutral 720p | 11.0 → 13.1 | 7.8 → 7.8 | 0.212 → 0.184 | 14.84 / 14.76 / 14.76 → 0 / 0 / 0 | 39.2 → 39.2 | 1213 → 1207 |
| Webcam, adjusted | 14.8 → 16.0 | 11.5 → 11.5 | 0.168 → 0.125 | 14.43 / 14.43 / 14.43 → 0 / 0 / 0 | 39.9 → 39.4 | 1219 → 1212 |
| Minimized static artwork | 11.2 → 7.0 | 4.2 → 0.4 | 8.672 → 0.020 | 1.00 / 0.08 / 0 → 0 / 0 / 0 | 34.7 → 35.7 | 1076 → 1076 |
| Four tabs sharing artwork | 23.5 → 8.0 | 15.3 → 0.5 | 9.091 → 2.513 | 1.17 / 0.08 / 0.08 → 0.29 / 0 / 0 | 35.7 → 35.7 | 1089 → 1084 |
| Tab creation and removal | 15.2 → 4.6 | 9.7 → 0.5 | 19.600 → 5.992 | 4.20 / 3.12 / 2.28 → 2 / 2 / 2 | 37.7 → 36.9 | 1090 → 1088 |

The empty editor reached the working-set target and remained above the 1% CPU target. The default webcam path used about 73% less CPU and showed no steady-state full collections. Its busiest GPU engine rose by 1.36 percentage points, a measured tradeoff on this endpoint. The adjusted path retained a significant CPU cost. Frequent artwork switching reduced allocation and private commit, with little change in resident memory.

Warm empty-editor startup averaged 923 ms before and 915 ms after. Four-tab startup was 1,045 → 973 ms, and switching-workload startup was 936 → 987 ms. The short trials show startup variability across workloads. Reopening and closing a complete saved workspace rewrote `outputs.json` before the change. The optimized run left the file untouched. During tab churn, Windows accounted for roughly 1.09 MB of process reads before and zero in the optimized trials.

## Frame cadence and visual correctness

| DirectShow graph, 10 seconds per version | Before | After |
| --- | ---: | ---: |
| Delivered FPS | 30.000 | 30.003 |
| Median sample timestamp step | 33.333 ms | 33.333 ms |
| Callback arrival interval, p95 | 35.01 ms | 34.40 ms |
| Artwork action to matching DirectShow sample, median | 43.61 ms | 34.54 ms |
| Artwork action to matching DirectShow sample, p95 | 66.15 ms | 56.75 ms |

The probe found zero timestamp gaps above 50 ms and matched 53 artwork actions in each version. The latency test starts at the WPF test action and ends at the DirectShow consumer. It excludes physical camera and OBS preview latency.

All 14 synthetic fixtures produced byte-identical RGB output. The cases covered the four background presets, sample poses, alpha blending, clipping, offset framing, webcam letterboxing, neutral webcam output, adjusted webcam opacity and color, missing input and avatar restoration. The comparison uses the visible RGB channels of the RGB32 capture format.

## Compatibility checks

- The Windows Release package built successfully. The standalone package enumerated the available Media Foundation inputs and the USB PnP recording endpoint. The stock DirectShow probe passed RGB32 format, orientation, frame changes and stale-feed fallback against the locally built DLL. The packaged diagnostic producer also passed against the registered camera. The existing artwork checks passed for voice thresholds and hold, keyboard and mouse priority, saved settings and the stable identity of renamed tabs.
- Using the real WPF mode control, a test output switched from Avatar to a live DroidCam endpoint and back on the same mapping. The other output kept publishing its original artwork. Global keyboard and mouse toggles changed the actual output while Camplay was minimized and a separate test window held focus. The mouse toggle replaced the keyboard toggle and then restored Idle.
- The USB endpoint delivered 99 live WASAPI readings over roughly two seconds. The Realtek input selected Talking and returned to Idle as the configured threshold crossed the live signal near −39 dBFS. Spoken-volume calibration and a physical webcam remain unverified.
- The recorded measurements and fixture scripts are in the local `.build/perf` directory. The Windows test settings, scene and added test registration were isolated from the user's saved Camplay and OBS setup.

## OBS process resources

The same isolated OBS process ran the before and after scenarios with zero, one and two active Camplay sources. Both sources retained their device identity and their distinct output when Camplay was minimized and restored. Each cell shows the mean before and after. These short samples include the whole OBS process, which retains allocations across source changes.

| Active sources | OBS private working set, MB | OBS private bytes, MB | OBS CPU, % | OBS GPU engine, % | OBS threads / handles |
| --- | ---: | ---: | ---: | ---: | --- |
| Zero | 85.0 → 93.9 | 193.0 → 206.5 | 0.32 → 0.32 | 0.05 → 0.05 | 64.0 / 2619 → 59.3 / 2641 |
| One | 93.1 → 101.4 | 208.6 → 221.4 | 0.68 → 0.64 | 3.78 → 3.81 | 66.5 / 2732 → 63.0 / 2736 |
| Two, Camplay minimized | 108.4 → 109.6 | 236.4 → 236.9 | 0.63 → 0.93 | 7.67 → 7.67 | 68.8 / 2823 → 66.0 / 2819 |

With two sources, Camplay itself went from 204.9 to 175.3 MB private working set, 299.9 to 236.0 MB private commit, and 0.09% to 0.01% CPU. For the optimized version, enabling two sources raised OBS private commit by about 30 MB and OBS CPU by 0.61 percentage points from the zero-source scene. That delta includes the DirectShow graph and OBS's own capture and rendering work. The sample showed higher OBS CPU with two sources, and varied enough to leave a standalone filter CPU comparison inconclusive.

The native filter code and protocol are unchanged. The filter still flips and copies RGB32 into a DirectShow allocator sample for every delivered frame, about 111 MB of frame data per second per source at 720p30, even when the producer image is static. Source-count measurements include this work and native memory inside OBS. A per-component heap trace would be needed to attribute that memory precisely.

## Continuous operation and resource lifecycle

OBS consumed two independent Camplay devices for 3,600.4 seconds on December 1, 2026. They negotiated 1280 × 720 XRGB at 30 fps and returned the expected distinct colors in all 118 paired screenshot checks. OBS reported 30 fps and no skipped render frames across 107,737 frames covered by the sampled counters. Camplay completed 90 extra-tab creation and removal cycles while those two feeds stayed active. The churn fixture created and disposed tabs through the WPF host. Per-user camera registration and removal were exercised with a separate temporary device.

Camplay was minimized for most of the run. The editor was briefly restored during separate interactive validation and then minimized again. That interruption changed the process memory level and left the feeds running. Private commit stabilized after the restore. Mean committed memory was 235.4 MB in minutes 5–10, 258.3 MB in minutes 30–35 and 254.1 MB in minutes 55–60. Mean handle counts were 1,085, 1,127 and 1,038 over those windows. Thread count stayed near 28. The managed heap was 5.7 MB at the end. This run showed a higher settled commit level following the restore, with no continuing rise in commit, handles or threads.

## Remaining work

- Profile the adjusted webcam path with a physical device before changing color processing or capture negotiation. It still performs a software adjustment and composition pass when requested.
- Use a privileged Windows trace on a dedicated machine for per-component native allocations, physical disk I/O and precise CPU stack attribution. Windows rejected system-wide CPU tracing on this machine.
- Repeat the multi-output benchmark with distinct large assets and separate live input devices to measure the cost of workloads with less sharing.

## Files changed

- Capture and input sharing in `app/Inputs.cs`, `app/SharedInputs.cs` and `app/VoiceGate.cs`.
- Frame publication, composition and diagnostics in `app/FrameOutput.cs`, `app/Renderer.cs`, `app/App.xaml.cs` and `app/Camplay.csproj`.
- Editor activity, artwork and persistence in `app/MainWindow.xaml.cs`, `app/OutputPanel.xaml.cs`, `app/OutputPanel.CustomArtwork.cs`, `app/ArtworkImage.cs` and `app/ArtworkEditor.xaml.cs`.
- Permanent performance requirements in `AGENTS.md` and test results in this report.
