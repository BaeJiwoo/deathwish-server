# Implementation Plan

User-provided static Blender maps can be built into local JSON resources and selected for the mesh room on both desktop client and server. See [map resource generation](../features/map-generation/README.md).

This plan covers the C# game server. Unity development takes place in a separate repository. Use TCP test clients to verify the server's protocol and lifecycle behavior.

Follow the review workflow in [AGENTS.md](../AGENTS.md). Each checkbox represents implementation, verification, and user review acceptance.

Stages 1 through 5 deliver connection, world admission, an admission response, and departure cleanup. Later stages add movement, snapshots, and quantization. The initial rates of 30 Hz and 10 Hz are configurable starting values.

The original player synchronization work is tracked in [GitHub issue #1](https://github.com/BaeJiwoo/deathwish-server/issues/1): admission completion (Stage 5), authoritative movement input (Stage 6), and full world snapshots (Stage 7) were integrated from playerSync into main. Unity integration assets are provided under integrations/Unity; the later feature sections and dated logs describe subsequent client integration. Issue task checks describe implemented functionality; stage review acceptance remains governed by this plan. Physics and animation extensions remain in DevelopmentRoadmap.md.

## Current checkpoint — room map loading

On 2026-12-05 the user identified the room map loader as the work to resume. At startup the server reads the room configuration, selects each room’s map and parses its geometry and spawns. The first admission creates the Bepu simulation. Unity uses the map ID and CRC-32 in JoinAck to select and check its local geometry. Review the [map resource and YAML checkpoint](#map-resources-and-room-layout).

## Numbered plan status as of 2026-12-04

| Stage | Current implementation | Recorded review state |
| --- | --- | --- |
| 1, 3, 4, 5 | Startup, fixed ticks, world admission and admission responses are implemented | Accepted checkboxes and supporting notes exist |
| 2 | Session lifecycle, registry and room membership are implemented | Original review checkbox remains open |
| 6 | Authoritative movement, input ordering and expiry are implemented | Review acceptance is not recorded |
| 7 | Full room snapshots, membership replacement and bounded coalescing are implemented | Separate review remains pending |
| 8 | Position fields still use float32; no position quantization is implemented | Next new numbered implementation after the pending movement/snapshot reviews |
| 9 | Load-test and deployment tooling exists in later feature checkpoints | Complete platform/load acceptance remains open |

- The `--player-sync` test entry covers Stage 6 movement and Stage 7 snapshots, including live two-client TCP integration.
- Fresh Windows verification: Release build completed with zero warnings/errors; `--player-sync` and the complete ConnectionTests executable both exited 0 without skips. A stale server lifecycle fixture was pinned to Flat after Atrium cover correctly intercepted its player ray. Live TCP movement, same-tick snapshots, falling, departure, shutdown, loop failure and port reuse passed. Unity Play mode and position quantization were not exercised.
- The [December 4 development record](devlog/2026-12-04.md) lists the checks run for these numbered stages.

## Main integration checkpoint — 2026-11-16

- The user requested merging the current playerSync implementation into main. The integration includes commits through 3689106 (Stages 5–7 and Unity integration assets); no new stage implementation is introduced.
- Linux verification with .NET 10.0.404: ConnectionTests and MockClient.Console builds passed with zero warnings/errors. The complete ConnectionTests executable exited 0 with no skipped checks, including real TCP admission, movement, matching client snapshots, departure, server shutdown, and port reuse.
- These results supersede the earlier Linux/TCP verification gaps below. Historical stage notes retain their original context. Unity live integration, Windows interactive input, standalone clients, and production load targets remain unverified in this merge task. Review checkboxes are not expanded to imply those checks passed.
- Local issue-tracking documentation and the separate 2026-11-15 development record were preserved alongside the remote implementation record. See [the integration log](devlog/2026-11-16.md).

## Stage 1 — Server startup and shutdown

- [x] Implementation and review complete.
- Add the console project, DotNetty dependencies, and GameServer.
- Bind the configured TCP endpoint and release resources on cancellation.
- Review: Startup failures are visible; shutdown releases the listening port.
- Status — Implemented; user accepted the Program.cs and GameServer.cs code review. Remaining verification is tracked below.
- Implementation — .NET 10 console application, DotNetty.Transport 0.7.6, configurable IP address and port, cancellation-driven cleanup of the listener, accepted connections, and event loops.
- Verified on Windows — Build passed with zero warnings and errors. TCP connection, occupied-port failure, cancellation with a connected client, port reuse, and invalid CLI arguments passed.
- Verification environment — NuGet service-index access failed. Packages were downloaded to a temporary local feed for build verification.
- Remaining verification — Interactive Ctrl+C shutdown and Linux execution. The terminal automation ended the host on Ctrl+C, so graceful shutdown was verified through the cancellation token instead.

## Stage 2 — Connection lifecycle

- [ ] Implementation and review complete.
- Add GameChannelHandler and ClientSession, with one handler per connection.
- Assign a unique SessionId and make disconnect cleanup idempotent.
- Review: Two clients connect independently; repeated disconnects are safe.

### Session and room commit checkpoints

Current configuration update: ServerOptions.cs centralizes default address, port, and room count.
ServerOptionsLoader reads the working-directory .env and process environment at startup;
precedence is CLI address/port, environment, file, then defaults. Invalid effective settings or
malformed file syntax fail before networking starts. The file reader does not mutate the process
environment. .env.example is versioned; local .env files are ignored. Configuration changes need
a restart, not a rebuild. See Protocol.md for supported file syntax and launch instructions.
Program passes immutable options to GameServer, which creates rooms 1 through RoomCount before
allocating networking resources. DefaultRoomCount remains 2 to preserve existing startup behavior.
RoomManager validates the count and preallocates rooms in a loop. Existing CLI address/port
overrides remain supported. Match lifecycle, reset, and dynamic room allocation are out of scope.
Earlier checkpoint references to rooms 1 and 2 describe the default configuration.

The current scope introduces room membership before fixed-tick gameplay. Implement and review one checkpoint at a time; commit after acceptance.

1. `feat: add client session lifecycle` - Create a ClientSession on channel activation with a server-generated Guid and its channel. Mark it disconnected exactly once on ChannelInactive. Status: implemented, awaiting user review. No registry or room state in this checkpoint.
2. `feat: add session registry` - Register, look up, and remove sessions; verify shutdown leaves no registered sessions. Status: implemented, awaiting user review.
3. `feat: add room membership management` - Add rooms 1 and 2, one room per session, and synchronized admission/departure cleanup. Status: implemented, awaiting user review.
4. `feat: define room join protocol` - Specify and encode room join requests and result codes. Status: implemented, awaiting user review.
5. `feat: handle room join requests` - Connect protocol handling to membership and return admission results. Status: implemented, awaiting user review.
6. `feat: add room join command to mock client` - Add JoinRoomAsync and `/join` with TCP verification. Status: implemented, awaiting user review.

Room policy: reject missing rooms and switching rooms; acknowledge same-room requests without duplicate membership. Keep empty rooms. Remove membership before unregistering a disconnected session. Room admission does not create a simulated player; Stage 4 will handle world admission through the world loop.

Checkpoint 6 implementation: ConnectionTestClient exposes JoinRoomAsync and shares request lifecycle handling with EchoAsync. Only one request may be outstanding; response type, payload, and requested room ID are validated. Valid admission failures are returned without closing the connection. Cancellation, malformed/mismatched responses, and I/O errors close it. Console supports interactive and one-shot `/join <positive roomId>` with five-second deadlines and visible result codes. Invalid interactive commands do not disconnect; rejected one-shot requests exit with code 1.

Checkpoint 6 verification: Tests and Console builds passed with zero warnings/errors; the full ConnectionTests executable exited with code 0. Real TCP tests used the production GameChannelHandler/SessionManager/RoomManager on a DotNetty listener: two clients shared room 1, duplicate admission succeeded, switching and missing rooms were rejected, Echo remained usable, and listener/channel-group/event-loop shutdown left no sessions or room members. Scripted TCP peers verified exact request bytes, split responses, wrong response types/room IDs, malformed results/lengths, overlapping requests, timeout, EOF, and truncated responses. The actual GameServer executable and Console also passed an interactive command sequence and one-shot success/rejection exit-code checks. That CLI smoke-test server process was terminated after testing; full GameServer.RunAsync cancellation and Unity integration remain unverified.

Checkpoint 5 implementation: GameChannelHandler dispatches EchoRequest and JoinRoomRequest. Join requests use the handler's session identity and RoomManager.Join; the response contains the requested room ID and admission result. The existing write helper is shared as SendResponseAsync. Valid admission failures keep the connection open; malformed payloads, wrong message direction, and failed writes close it and trigger membership/session cleanup. No socket I/O occurs under the room lock. MockClient changes remain in checkpoint 6.

Checkpoint 5 verification: Build passed with zero warnings and errors; the full ConnectionTests executable exited with code 0. New EmbeddedChannel checks passed for successful and duplicate admission, missing rooms, rejected room switching, two independent senders, mixed Echo/join response ordering, every request split point, malformed lengths/IDs, response-direction rejection, disconnect cleanup, and injected response-write failure cleanup. Existing protocol, room concurrency, Echo, and TCP client lifecycle checks passed. Real TCP room round trips remain for checkpoint 6; output queue limits remain deferred.

Checkpoint 4 implementation: Shared JoinRoomRequest (type 3) carries a positive int32 RoomId. JoinRoomResponse (type 4) carries the requested RoomId and one result byte. RoomJoinResult moved from Server to Protocol with explicit stable values 0 through 3. PacketCodec encodes complete frames and decodes exact-size payloads using big-endian integers; invalid IDs, lengths, and result codes are rejected. EncodeEcho now rejects non-Echo types. Protocol.md defines layouts, failure semantics, examples, and compatibility. PacketReader recognizes the new types, but endpoint dispatch and client requests remain deferred to checkpoints 5 and 6.

Checkpoint 4 verification: Build passed with zero warnings and errors. ConnectionTests exited with code 0. New protocol checks passed for exact wire bytes, all result codes, minimum/maximum IDs, every split point, mixed combined frames, and rejection of malformed payloads and invalid encoder arguments. Existing session, room concurrency, Echo, and TCP client lifecycle tests passed. Actual room request/response networking is not implemented in this checkpoint.

Checkpoint 3 implementation: Each server run creates a RoomManager using its SessionManager, then shares both with connection handlers. Rooms 1 and 2 remain available when empty. RoomManager owns the session-to-room map and serializes Join/Leave with room membership updates under one lock. Room exposes its ID, member count, and copied member IDs. No second membership field is stored on ClientSession. Unknown or disconnected sessions cannot join; missing rooms and attempts to switch rooms return explicit results. Same-room joins return success without duplicate membership. Leave is idempotent and permits later admission while still connected. ChannelInactive marks the session disconnected before removing room membership, then unregisters the session. A join overlapping disconnect may succeed before cleanup, but cannot leave residual membership after cleanup completes. No socket I/O occurs under the membership lock.

Checkpoint 3 verification: Build passed with zero warnings and errors. ConnectionTests exited with code 0, including admission rules, immutable member snapshots, departure/rejoin, disconnect and protocol-error cleanup, room cleanup on channel-group shutdown, and 32 iterations of simultaneous admissions and admission/disconnect races. Existing Echo and TCP client lifecycle checks passed. Room tests use EmbeddedChannel and direct server API calls; room packets, console join commands, capacity limits, gameplay, and real TCP room admission are outside this checkpoint.

Checkpoint 2 implementation: Each GameServer.RunAsync invocation owns one SessionManager shared by its connection handlers. ConcurrentDictionary protects cross-connection registration, lookup, and removal. The handler registers a fresh session on activation and removes it on its first inactive notification. Mutation methods are internal; public access is limited to Count and TryGetSession. Lookup does not guarantee that the connection remains open after returning. Existing channel-group shutdown closes connections and drives removal; the registry is not cleared to conceal missing lifecycle callbacks.

Checkpoint 2 verification: Single-node build with shared compilation disabled passed with zero warnings and errors. The complete ConnectionTests executable exited with code 0. Checks covered lookup, registration counts, duplicate activation/disconnection, protocol-error cleanup, eight-channel group shutdown, 32 parallel connection lifecycles, existing Echo framing, and TCP client closure/timeout behavior. Group shutdown was tested with EmbeddedChannel; full GameServer shutdown over real TCP and Unity integration remain unverified.

Checkpoint 1 verification: `dotnet build tests/DeathWish.ConnectionTests --no-restore -m:1 -nr:false` passed with zero warnings and errors. EmbeddedChannel checks passed for distinct session IDs, channel association, repeated activation, independent disconnection, repeated close/inactive notifications, and protocol-error disconnection. Existing in-memory Echo regression checks also passed. The TCP lifecycle checks reported `SKIP` because the environment denied socket connections; real TCP session lifecycle and Unity verification remain pending. The initial default parallel build failed without compiler diagnostics; the single-node build above succeeded.

## Stage 3 — Fixed tick execution

- [x] Implementation and review complete.
- Design specification — [World tick class specification](WorldTickDesign.md) defines per-room GameWorld, shared WorldLoop, statistics, configurable SERVER_TICK_RATE, lifecycle, and review criteria.
- Status — Implemented and verified on Linux. The user finished code review with no requested changes and explicitly authorized Stage 4; Stage 3 review is accepted. Git history confirms commit ffea8e3 (`feat: add configurable fixed-tick world loop`).
- Add WorldLoop and GameWorld.Tick with an initial rate of 30 Hz.
- Use monotonic elapsed time and a fixed simulation delta.
- Bound catch-up work and record tick overruns.
- Review: Ticks never overlap; cancellation stops the loop cleanly.
- Implementation — Each room owns a GameWorld. A single-use WorldLoop updates worlds in room ID order outside DotNetty event loops, with fixed simulation delta and rational monotonic deadlines. Each catch-up batch runs at most four ticks; excess deadlines are skipped without advancing simulation counters. Timer waits round up to at least 1 ms, including after backlog is dropped. Immutable statistics report completed ticks, processing overruns, duration, and dropped time.
- Configuration — ServerOptions.TickRate defaults to 30. SERVER_TICK_RATE resolves process environment, .env, then default; a positive int32 is required and changes take effect after restart. Existing CLI address/port syntax remains unchanged.
- Lifecycle — GameServer starts the loop only after binding, observes cancellation and loop failure, closes the listener, awaits the loop, then closes connections and event loops. All cleanup operations are attempted; original failures are preserved or aggregated. An internal TimeProvider constructor supports deterministic integration checks.
- Verified on Linux — .NET 10.0.404 builds of ConnectionTests and MockClient.Console passed with zero warnings/errors; the full ConnectionTests executable exited 0. New checks cover first-tick timing, 30 Hz scheduling over 300 ticks, fixed delta, copied/ordered worlds, concurrent-start rejection, bounded catch-up, sustained overload, statistics, high-rate yielding, cancellation, partial-tick failure, and loop fault propagation. Existing protocol, session, room, and TCP client checks passed.
- Integration verification — Actual GameServer runs with two connected clients passed admission, Echo, cancellation, simultaneous loop fault/cancellation, disconnect, occupied-port failure, and port reuse. A separate production executable smoke test loaded an isolated .env with 3 rooms and 60 Hz, returned exact Echo bytes, advanced 14 ticks, and exited 0 on SIGINT with client EOF and port reuse. Existing TCP room tests directly assert empty session/member registries after shutdown; the GameServer tests observe public socket lifecycle rather than accessing its local registries.
- Remaining limitations — World ticks currently advance counters only. Player state, commands, and gameplay remain Stage 4 and later. One slow room delays every room; no performance target, Windows run, or Unity integration has been verified for this change. The default host SDK is .NET 8, so verification used an isolated /tmp/deathwish-dotnet10 SDK without changing project targets.

## Stage 4 — World admission and removal

- [x] Implementation and review complete.
- Add WorldCommand and PlayerState; only the world loop mutates player state.
- Queue Join and Leave in connection order and assign PlayerId on admission.
- Bound admission and per-tick command processing; guarantee departure cleanup.
- Define queue overflow behavior so a full admission queue cannot discard departure cleanup. Ignore commands for departed sessions.
- Review: Immediate disconnect, duplicate Leave, and shutdown leave no players behind.
- Status - Implemented and verified on Linux; user explicitly authorized Stage 5 on 2026-11-15, accepting the Stage 4 review checkpoint. Git history confirms 0b49e0a (feat: add tick-based world admission and departure).
- Design — [World admission and departure](WorldAdmissionDesign.md) defines bounded admission reservations, per-tick processing, player IDs, snapshots, and terminal cleanup.
- Implementation — RoomManager serializes admission/leave with membership changes. Each accepted admission has a distinct token and reserves space for one Join and one Leave. Defaults are 1024 outstanding admissions and 128 processed commands per room per tick; queued commands are bounded by 2048. Capacity includes pending, active, and departing admissions until Leave is consumed. Full capacity returns WorldUnavailable without adding membership. Stale Join commands are skipped but consume processing budget; duplicate or old Leaves cannot remove a rejoined player.
- Player state — GameWorld alone assigns increasing positive long PlayerIds within a world run and maintains immutable PlayerState values with SessionId and initial Vector3.Zero position. Public readers receive copied snapshots; room members and world players may temporarily differ while commands wait. No movement or physics is implemented.
- Protocol — JoinRoomResponse adds WorldUnavailable=4; values 0–3 and layouts are unchanged. Success means reservation accepted, not player creation completed. Older codecs reject value 4 and must be updated. JoinAck with PlayerId/tick/spawn remains Stage 5.
- Shutdown — WorldLoop finally closes every world command queue and clears players/reservations on cancellation, pre-cancellation, and failure. Shutdown cleanup is terminal, outside the per-tick budget, and runs on the world owner. Later channel departure callbacks become harmless no-ops for closed queues. GameServer stops admission and also finalizes worlds if binding failed before loop startup.
- Verified on Linux — ConnectionTests and MockClient.Console builds passed with zero warnings/errors using .NET 10.0.404. The full test executable exited 0. Checks cover deferred creation, duplicate admission, snapshot isolation, same-session rejoin ordering, active/pending capacity, full-queue departures, stale joins, old departure tokens, 32 concurrent join/tick/disconnect races, pre-cancelled/normal/failing loop cleanup, and stopped-world rejection. Real TCP tests assert two distinct players after ticking and zero players/reservations after departure. Protocol tests round-trip result 4 and reject unknown values; MockClient accepts WorldUnavailable without disconnecting. Existing tick, server lifecycle, session, room, and Echo tests passed.
- Remaining limitations — Capacity/budget are code defaults, not runtime options. A slow world still delays other rooms. Terminal cleanup is bounded by admitted capacity but does not enforce the ordinary per-tick budget. Stage 5 notification, production load targets, Windows, and Unity integration remain pending.

## Stage 5 — Binary admission response

- [x] Implementation and review complete.
- Create `docs/Protocol.md` with frame length semantics, message IDs, byte order, maximum frame size, field layouts, and malformed-packet behavior.
- Use DotNetty length framing and PacketCodec for JoinAck payloads.
- Return PlayerId, ServerTick, and spawn position after world admission.
- Send through ClientSession without awaiting socket I/O in the world loop.
- Define buffer ownership and handle failed writes and slow connections.
- Keep reliable responses ordered and bound pending output. Disconnect a session when it exceeds the defined output limit.
- Review: A TCP test client decodes the exact documented bytes.
- Review: Split frames, combined frames, and invalid lengths are handled correctly.

- Status - User authorized Stage 6 on 2026-11-15 after the Stage 5 review discussion. Review accepted; the real TCP verification limitation remains tracked below. Git history confirms cca8223 (feat: add world admission acknowledgements and bounded session output).
- Implementation - JoinAck type 5 carries room ID, player ID, creation tick and unquantized spawn position. Creation emits one notification; duplicate room requests only repeat the reservation response. Session output ordering guarantees the initial reservation response precedes JoinAck.
- Output - All reliable responses use one session FIFO, bounded to 64 frames/256 KiB including one in-flight write. Overflow, failed writes and a five-second write timeout close the connection. World ticks do not await socket completion. Production adds DotNetty.Codecs 0.7.6 length framing.
- Client - MockClient receives asynchronous JoinAck alongside request responses; WaitForAdmissionAsync and /join expose the actual admission state. Malformed, duplicate, unsolicited and mismatched admission messages close the client.
- Verification on Windows - .NET 10.0.404 builds succeeded. ConnectionTests reported NU1900 warnings because NuGet vulnerability data was inaccessible; Console build had zero warnings/errors. In-memory checks passed for exact bytes, every split point, combined frames, malformed payloads, production length decoding, world ordering, duplicate join, output overflow, timeout and cleanup, plus existing regression checks. Full runner exited 2: real TCP connection denied with SocketException 10013. TCP assertions were added but are not claimed as passed.
- Remaining - Run ConnectionTests and the Console /join command in an environment allowing loopback TCP; Unity, Linux Stage 5 validation and production load targets remain unverified. Output limits are code defaults; movement and snapshots remain Stages 6 and 7.

## Stage 6 — Server-authoritative movement

- [ ] Implementation and review complete.
- Add MoveInput with an input sequence and movement direction.
- Document movement speed, coordinate axes, direction normalization, sequence comparison including wraparound, and the stale-input timeout in `docs/Protocol.md`.
- Validate finite values and direction bounds; associate input with its session.
- Keep the latest movement state per player and stop stale input after a timeout.
- Review: Packet frequency does not change movement speed; stale input stops movement.

- Status - User authorized the WASD client and snapshot work on 2026-11-15. Stage 6 code review acceptance has not been explicitly recorded; it remains unchecked.
- Protocol - MoveInput type 6 carries uint32 sequence and float32 X/Z direction. Codec rejects nonfinite/out-of-range components and wrong lengths. Session identity selects the admission; no client position or time is trusted. No input response is sent.
- Simulation - 5 m/s maximum on XZ, clamping direction length to 1 while preserving smaller analog values. Join/Leave processing precedes one movement update per active player per tick. Updated PlayerState snapshots are copied and published by the world owner.
- Input storage - One synchronized latest-input slot per admission replaces a movement command queue. Storage stays bounded by admission capacity; movement cannot crowd out Leave. Pending admissions retain receipt age; departed/closed slots reject input, and rejoin starts fresh.
- Ordering and expiry - First sequence arbitrary, subsequent unchecked uint32 distance must be in (0, 2^31); duplicates/old/ambiguous input neither replace state nor refresh age. Monotonic receipt age >=250 ms stops movement without clearing sequence history. GameServer passes the same TimeProvider to the world loop and admission slots.
- Client - SendMoveAsync after JoinAck sends without awaiting a reply and shares an operation guard with Echo/join. Interactive /move x z increments sequence and sends one sample; held-input refreshing is up to the caller.
- Verification - Windows .NET 10.0.404 builds passed; deterministic/in-memory tests cover wire bytes, splits/combined frames, invalid floats and lengths, normalized/analog speed, packet-frequency independence, stop, exact expiry, wraparound, pending admission, delayed departure, rejoin, shutdown, sender isolation and concurrent input/tick processing. Real TCP movement assertions were added to RoomClientTests, but loopback connection remains denied (10013); full test runner exits 2 (SKIP). NuGet vulnerability metadata retrieval reports NU1900; no compile errors.
- Remaining - Real TCP, Linux and Unity validation remain unverified. No physics, map limits, acceleration, transport input-rate limiter or runtime movement options. No position packets/broadcast until Stage 7. Constants touched in PacketCodec/GameWorld now use UPPER_SNAKE_CASE, with call sites updated.

## Stage 7 — World snapshots

- [ ] Implementation and review complete.
- Add WorldSnapshot with ServerTick and player states; start at 10 Hz.
- Specify full-snapshot semantics for player creation and removal on the client.
- Document snapshot field layouts and ordering after JoinAck in `docs/Protocol.md`.
- Bound pending sends and coalesce snapshots that have not started transmission.
- Review: Two TCP test clients decode matching membership and positions for the same server tick without blocking ticks.

- Status - Implemented with explicit user authorization to extend through MockClient and Unity movement; awaiting review.
- Server - Full type-7 room snapshots at 10 Hz simulation time (capped by tick rate), after lifecycle and movement; ordered player IDs, immutable shared encoding, reliable responses before first snapshot, one coalesced unsent snapshot per connection within existing output bounds.
- Wire - Up to 1024 players require a snapshot-only maximum payload of 20,494 bytes. Existing request and Echo bounds remain unchanged. New clients must be deployed with this server.
- Clients - Core exposes the latest immutable snapshot. Windows Console /wasd polls held keys at about 30 Hz and supports arrow-key yaw, focus-loss stop and position display. It requires a standalone Console Host window (launcher provided). Console and Unity share bounded rotated-input conversion. Unity's saved SyncTestScene uses a preplaced Canvas with Inspector-wired buttons and local server X/Y/Z. The Game view renders blue local and yellow remote capsules on a white lab platform, with a third-person camera following the local player. Mouse X/Y orbits the camera and WASD uses camera yaw. Scene-view Gizmos still show exact positions and IDs. Departures remove visuals. The later gravity integration uses Bepu on the server. Unity blends both local and remote Game-view markers over 100 ms and follows the rendered local position with the camera.
- Integration boundary - The original Unity project's opening/package errors were repaired and its previous movement screen was Play-mode verified. The new SyncTestScene revision is prepared under integrations/Unity, but remains unapplied to the original sibling project because it is outside the writable workspace. The installer backs up old auto-start scripts, adds the installed Unity 6 uGUI 2.0.0 package, and preserves scene customizations on reinstall. No review acceptance is inferred.
- Scene verification - Unity API compile check passed with zero warnings/errors, including editor Gizmo code. Windows PowerShell 5.1 installer regression passed. In a disposable project opened with actual Unity 6000.3.11f1, scene import verified Canvas references, fonts and button wiring. Play-mode checks passed local coordinates, telemetry, remote departure and disconnect reset using synthetic snapshots; local/remote Gizmos and the Canvas were visually confirmed. Corrected Unity 6 LegacyRuntime font references to file ID 10102 after the initial import exposed invisible text. Live TCP movement, focus behavior, two-client synchronization and standalone builds remain unverified.
- Verification - In-memory snapshot checks cover exact bytes, split/combined packets, maximum capacity, malformed state, room isolation, equal snapshots, departure, movement ordering, cadence and stalled-output coalescing. TCP equality assertions are added but environment connection denial still prevents execution. Added regression checks for rotated client input and Windows PowerShell 5.1 manifest repair/reinstallation. See today's development log for final build/test results. Follow [Testing.md](Testing.md) for the VS Code, Console and Unity manual review steps and expected results.


## Player gravity and floor collision (issue #2)

Review each unit before committing it and starting the next unit.

1. Gravity integration and server configuration — approved and committed. Configure the downward acceleration magnitude with `SERVER_GRAVITY_METERS_PER_SECOND_SQUARED` (default 9.81, finite and nonnegative). Unit 4 transfers vertical velocity and integration to the Bepu body.
2. Generic box and finite horizontal plane colliders — approved and committed. Both carry their own world center and dimensions and expose world bounds through Collider. Mixed-list tests cover independent placement and movement. Player dimensions and placement belong to the integration step.
3. Per-world collider list and origin floor — approved and committed. Each world creates one 100 m × 100 m plane at Y = 0 (expanded after the original floor review). Room creation tests verify bounds and independent list and floor instances.
4. BepuPhysics movement and floor contact — implemented, awaiting review. Replace the uncommitted custom sweep with an isolated server simulation using BepuPhysics 2.4.0. Drive an upright player box by horizontal velocity with engine-integrated gravity. Create the simulation from the room gravity setting and its static collider list. Register each box as a Bepu box and each plane as two upward-facing triangles. Enable continuous detection on the player. Verify walking, stopping, high-speed landing, edge support and falling without input at 30 Hz.
5. Room tick integration — implemented at user request, awaiting review. Create the room simulation on first admission, add/remove player bodies, apply horizontal velocities, step once per occupied tick, publish foot positions and dispose on shutdown. Two TCP clients verified matching authoritative positions after walking off the floor and stopping horizontal input in midair.

## Stage 8 — Position quantization

- [ ] Implementation and review complete.
- Define units, range, rounding, overflow handling, and protocol compatibility.
- Update `docs/Protocol.md` with the quantized layout and reconstruction rules.
- Quantize positions in PacketCodec while retaining float simulation state.
- Review: Boundary values and reconstruction error match the documented contract.

## Server-authoritative animation review stage

- Start from the server and Unity client `main` branches. Use the existing jump, camera ray and shoulder integration as the compatibility baseline for the current Unity scene.
- Reproduce the authored in-place walk, stand, parent-first pose calculation and bone-aligned OBB checks from the [animation PoC verification](https://github.com/BaeJiwoo/PoC_ServerAuthoritative_Animation/blob/07384e54a585e700cdb0db5ecfd779ab75e842cc/README.md#검증) on an original 11-bone DeathWish rig.
- Derive server yaw and walk phase from accepted planar movement after physics. Use the existing connection and coalesced position cadence with an opt-in, complete animation snapshot.
- Apply delayed interpolation to authoritative root and bone data in Unity. Verify rig mismatch, gap reset, stable idle, wall contact, mixed legacy and animated connections, and the match between server bone/box coordinates and Unity transforms. This stage uses the existing Bepu raycast bodies and exercises the new OBBs as pose diagnostics.
- Retarget the replicated pose to the Bob FBX in the Unity client. Show the latest received tick position and the delayed position together and check their coordinates against the snapshot and the displayed marker.
- Review status: awaiting user review on the animation branch.

### Head and body hit feedback

- Resolve the nearest posed player box or map surface on the server. Log the shooter, target and hit region. Health and damage amounts are outside this stage.
- Display a short X and play a tick on the shooter's Unity HUD when a player hit is confirmed. Distinguish head hits with a red X and a brighter tone.

### 슈터 자세와 AR 소총 장착

캐릭터는 에셋 저장소의 AR 모델을 양손에 들고 카메라가 바라보는 방향을 조준한다. 오른손 손바닥에 모델의 손잡이 원점을 놓고 왼팔의 팔꿈치와 손목을 모델의 지지점에 맞춘다. 정지 중 카메라를 돌리면 그 자리에서 방향을 바꾸고, 이동 중에도 좌우·상하 조준이 카메라를 따른다. 좌클릭하면 사수의 화면에 총구 소켓에서 조준 방향으로 궤적이 즉시 보인다. 서버가 명중을 확인하면 실제 탄착점에 충돌 효과를 표시한다.

**구현 · 리뷰 대기.** 서버는 물리 처리 후 실제 이동으로 걷기 상태·누적 주기·방향을 결정한다. Unity는 이동 입력과 카메라 yaw·pitch를 19번 패킷으로 함께 전송한다. 서버는 마지막 수락한 조준 방향을 20번 스냅숏의 플레이어별 보행 상태에 포함한다. 클라이언트 Animator가 ShooterPack 전진 걷기와 정지 클립을 표시한다. 기존 위치·관절각·보행 클라이언트는 각각 7·17·18번을 사용한다.

- 사격은 ShooterPack의 `idle aiming.fbx` 위에 반동을 합성한다. 로컬 클릭 때 즉시 재생하고 서버가 처리한 발사는 4번 모드의 같은 방 관찰자에게 21번 이벤트로 전달한다. 적중·빗나감 판정과 발사자의 궤적은 클릭 때 기록한 레이와 총구를 사용한다.
- 클립에는 골반·허벅지·정강이·발·발가락 동작을 담고, 전진 이동은 서버 발 좌표로 적용한다. 상체 조준과 총구 소켓은 같은 표시 시각을 따른다.
- 검증 기준은 서버에서의 정지·벽 접촉·레이캐스트, 서로 다른 클라이언트의 혼합 접속, 주기 경계의 보간, 실제 Unity Animator의 클립 재생, 정지·옆걸음 중 로컬 카메라와 총구 방향의 일치, 원격 조준 복제와 늦게 입장한 플레이어의 첫 스냅숏이다.

## Stage 9 — Platform and load validation

- [ ] Implementation and review complete.
- Run the same connection, movement, and shutdown scenarios on Windows and Linux.
- Agree on target player count and input rate before judging performance.
- Measure tick duration, overruns, allocations, queue depth, and pending sends.
- Review: Record results and any unverified platform or load targets.

## Connection-test checkpoint before Stage 2

- [ ] Implementation and review complete.
- Add `mockclient/DeathWish.MockClient.Core` and `mockclient/DeathWish.MockClient.Console`.
- Add per-connection server logging and length-prefixed typed Echo handling in `GameChannelHandler`.
- Keep connection-test transport reusable from Unity through .NET Standard 2.1.
- Specify framing, limits, and execution commands in [Protocol.md](Protocol.md).
- Status: Implemented; awaiting user review and runtime verification.
- Build verification: Server, Core, and Console builds passed with zero warnings and errors.
- Verification limitation: Local TCP connection attempts were denied by the execution environment. Echo round trips, concurrent clients, timeout behavior, and disconnect logs require runtime verification.
- Stage 2 will extend the handler with ClientSession and session identity.
- Review fix: Continuously receive in Core and expose `Disconnected` so server closure interrupts console input waiting. Pending Echo requests fail on closure; runtime shutdown verification remains pending in an environment permitting TCP.
- Communication review: Reject duplicate Connect and Echo-before-connect calls, preserve cancellation causes, validate Echo content in Core, and report timeouts explicitly.
- Regression checks passed: fragmented headers/payloads, combined/empty frames, 4096-byte boundary, oversized/invalid UTF-8/type/direction rejection, Echo-before-connect, and Connect-after-disposal. Socket lifecycle checks remain blocked by TCP access denial.

## Deferred design considerations

- [ ] Review resource ownership in `GameServer.RunAsync` before introducing separate lifecycle methods or broadcasting.
  - Keep `acceptGroup` and `connections` local while `RunAsync` owns their creation, use, and cleanup.
  - Reconsider making `acceptGroup` a field if `StopAsync` or `DisposeAsync` needs to manage event-loop shutdown.
  - Reconsider making `connections` a field if other methods need to broadcast or close connections.
  - Before moving either resource to a field, define initialization and cleanup ownership, access before startup and after shutdown, and concurrent or repeated `RunAsync` behavior.

## Binary Echo review update

- Shared DeathWish.Protocol now defines a 3-byte header (big-endian payload length and message type), PacketReader, and Echo codec. This brings basic framing forward from Stage 5; JoinAck remains in Stage 5.
- Server and MockClient use the shared protocol. Maximum payload is 4096 bytes. Old newline clients must be updated.
- Awaiting user review. TCP and Unity runtime verification remain pending.

## PhysicsLab test map (issue #3)

1. Extract the shared static triangle map from Blender — approved and committed (3345fca). See [coordinate contract, reproduction and geometry checks](../maps/PhysicsLab/README.md).
2. Register the selectable map as static Bepu geometry — approved and committed (34ec358). The highest configured room ID selects PhysicsLab. Lower rooms use the flat floor. Spawn, floor, platform opening, ring passage and rim contact passed with server player bodies.
3. Player traversal — implemented, awaiting review. Encoded movement inputs cover both ramp seams in both directions, the platform opening, and head-on and diagonal wall approach. A beveled sole prevents snagging at the ramp toe. Ring contact passed in stage 2.
4. Unity map display — implemented for review in deathwish-client. Live Unity Play mode verified admission to PhysicsLab, mesh counts, and switching back to the flat room.
5. Two clients in the lab now receive distinct nearby spawn positions and render each other in a live Unity camera check. The full connection regression suite passed. The two-client traversal route remains pending.

Review each unit before committing and moving to the next. Stages 2–5 depend on the Bepu server work in #2.

## Player jump and camera query

Implemented for review. Space requests one grounded jump to player height. Left click queries the room from the third-person camera and returns the nearest hit to the requesting client. Review jump apex, landing, camera offset, self exclusion and replication.

## Local bot scenarios and EC2 automation — 2026-11-28

- [ ] Implementation and user review complete.
- User authorized implementation of the proposed local-bot / editable-scenario / EC2 automation scope and requested a README.
- Implemented `DeathWish.LoadTest`, five JSON scenarios, receive and server performance counters, local test runner, CloudFormation/SSM deployment scripts and execution documentation.
- Review and verification: see [EC2 and local-bot README](../infra/ec2/README.md) and [development log](devlog/2026-11-28.md).
- Builds, scenario validation, CLI failure reporting, script orchestration with stubbed external commands and existing in-memory checks passed. Real TCP integration is blocked by environment access denial; Linux publish is blocked by NuGet DNS; actual AWS deployment is unverified (AWS CLI unavailable).
- Existing stages remain unchanged. User review acceptance, production performance and successful AWS deployment are not implied.
- Reporting extension: repeatable pipeline, PNG/HTML generation, baseline comparison and data-quality handling implemented; see docs/LoadTestReports.md. Synthetic report tests and actual failure-path batch verified; live EC2 remains unverified. Review pending.

- Shell compatibility: PowerShell 7-only dependencies removed from test/deploy/report scripts. Verified on Windows PowerShell 5.1 and PowerShell 7; details in 2026-11-28 devlog. Live TCP/AWS verification remains outstanding.

- Follow-up pipeline review: corrected input pacing and tick sampling, graceful owner-triggered shutdown, scoped EC2 collection and conditional cleanup, and repeatable report regeneration. See the [run guide](TestQuickStart.md) and [verification record](devlog/2026-11-28.md).

- The primary AWS entry point is `start-aws-test.ps1`. It handles Windows CLI setup and interactive sign-in, provisions an isolated stack, runs local bots and collects results before cleanup. A new project configuration selects a Seoul `t3.small` for the two-bot smoke scenario. IAM Identity Center onboarding is available with `-Sso`. Both bots completed the live Seoul EC2 smoke run on 2026-11-28, and its server CSV, logs and reports were collected.
- Interactive sign-in suppresses AWS CLI's optional agent setup. A personal login that returns 255 continues only after STS verifies the intended test profile.

## Damage and respawn

Implemented for review. Player hits reduce health by 25. At zero health the server disables the player for five simulation seconds and then respawns the same ID at the origin. Unity receives health and life numbers in mode 5.

## Moving hitscan

Implemented for review. Message 23 pairs the queued camera ray with the displayed snapshot interval. The world loop resolves a bounded historical query and applies damage to the current life. The [November 29 replay and verification results](devlog/2026-11-29.md) cover all 30 recorded shots, cover, intentional misses, unavailable times and respawn. Live TCP verification remains pending.

## Map resources and room layout

Registered maps live in `maps/<Name>/<Name>.json` (PhysicsLab = 1, Atrium = 2 in `GameMaps`). The server embeds each file, and the Unity installer copies the same files to `Resources/Maps/`. When creating the room, the server reads its map geometry and spawns. The first admission creates the physics simulation from that geometry. JoinAck carries the map ID and CRC-32. Unity selects the matching map and warns on a checksum mismatch. The shipped YAML chooses from Atrium and PhysicsLab independently per room at startup. `SERVER_ROOM_MAPS` can specify an explicit layout. Map spawn positions are used for admission and respawn. Jump-pad behaviour remains pending.

### YAML startup configuration and random room maps - 2026-12-03

- [ ] Implementation, verification and user review acceptance.
- User authorized this single checkpoint under AGENTS.md. Read `server.yaml` at boot, validate configuration before creating rooms, and independently choose one map from the configured pool for each room. Keep that choice for the lifetime of the room.
- Preserve CLI address/port and environment overrides, explicit `SERVER_ROOM_MAPS`, and legacy `.env` loading when no YAML file is available. Add `--config <path>` for an explicit required YAML file and include the default YAML in build/publish output.
- Review criteria: YAML syntax/schema/value failures, override precedence, random selection within the pool, stable room ownership, matching JoinAck map/checksum, and existing configuration/admission regressions.
- No live map reload, match-end world replacement, protocol changes or Unity changes in this checkpoint. Implementation and test results will be recorded before review; the checkbox remains open until user acceptance.
- Implemented and verified. On December 5 the user requested integration into main. Release build completed with zero warnings/errors; `--server-config` passed legacy/YAML configuration, deterministic random pools and repeated EmbeddedChannel admission checks with matching map IDs/checksums. Published output passed YAML discovery, CLI/environment overrides, graceful shutdown, port reuse and invalid-startup checks.
- On December 3 the full regression run timed out in the TCP shutdown test. On December 4 the full suite passed. On December 5 live TCP verified the map ID and CRC-32 across both rooms and a repeat admission. A Windows Unity test player exercised Atrium, PhysicsLab, an external PhysicsLab replacement, and the checksum mismatch warning. See [the map-loading review](devlog/2026-12-05.md).
- Current map data correction: the server already consumes spawn positions from the JSON. Jump-pad metadata remains unused.
## Character movement

Implemented for review. The world handles directional dashes, crouching with stand-up clearance, and sprinting. Unity requests locomotion snapshots for both the local player and other players in the room. The [movement rules](GameplaySystems.md) and [wire format](Protocol.md#locomotion) describe this stage.
## Combat audio and incoming damage feedback

Implemented for review. Unity plays gunfire and footsteps and uses snapshot health to drive a vascular vignette. Players who opt into mode 7 receive a private bearing for a confirmed incoming hit. The wire details are in the [protocol](Protocol.md#shot-feedback).
## Five-second barrier

Implemented for review on the dedicated feature branch. The authoritative room validates the placement request, simulates the temporary wall, includes it in current and rewound shot queries, and distributes the roster to subscribed clients. Unity uses Q to summon and V to switch shoulders. See the [wire specification](Protocol.md#summoned-barriers).

## Atrium free-for-all practice

The practice host opens room 2 for one player and nine bots. The server credits kills, deaths and assists and sends the player's totals to the Unity combat HUD. See the [practice notes](devlog/2026-12-02.md).

## Main-menu matchmaking

User approved proceeding from the main-menu and matchmaking review to hitscan presentation. TCP accept reserves a seat, then the game client's score-enabled admission request confirms the room and creates the player on a world tick. Each room has ten seats including bots. Explicit room selection remains available to practice and testing clients. Run `dotnet run --project tests/DeathWish.ConnectionTests -c Release -- --matchmaking` to verify room selection, simultaneous accepts, capacity, reservation expiry and reconnection. See the [admission protocol](Protocol.md).

## Hitscan shot presentation

Each accepted local shot displays a full tracer from the muzzle along the aim direction. The line fades in 75 ms. A confirmed impact appears at the server's hit point, and head or body hits trigger the HUD marker. Review delayed replies, misses, protected targets and repeated shots separately. Observers receive a firing event and render a directional tracer from the remote player's displayed pose. See the [client integration](integrations/Unity/README.md) for the shooting controls.

For muzzle-origin shots, capture the rifle socket and camera from the same rendered pose. Verify that the server resolves the shot from that muzzle toward the crosshair, including the case where only the shoulder camera can see the target. Verify that the first visible tracer starts at the barrel in both shoulder views and that older camera-ray messages remain compatible. See the [wire format](Protocol.md#render-time-hit-detection).

At an Atrium wall, Bob must bring the rifle in before the barrel clips through the surface. A click while the weapon is obstructed must produce no shot, sound or recoil. Check that backing away restores normal fire, that opposing barriers block the weapon and that the owner can still shoot through their own barrier. Review the rendered rifle and shot events as well as the target's health.

For each confirmed impact, review the small white-gold flash from the side as well as from the shooter's camera. It starts at full brightness and disappears within 70 ms. Wall and floor hits should face outward from their respective surfaces. Misses and rejected shots should have no impact effect. Keep the shooter's confirmed coordinates, HUD hit markers and existing tracer timing.

## Character selection

Implemented for review. The main menu offers Bob, Ember and Jade before connecting. A scored admission with a character ID locks that choice on the server. New observers receive the full character roster on each gameplay snapshot. A respawn restores the selected profile; a new admission can choose again.

Server gameplay values live in `data/characters` and `data/skills`. The shipped profiles have empty skill slots. Skill definitions remain available to isolated mechanics tests. The Unity appearance catalog maps the same IDs to model, tint and menu labels. The first three entries share the Bob rig and collision dimensions. Run `dotnet run --project tests/DeathWish.ConnectionTests -c Release -- --characters` to exercise mixed-client admission, abilities, death, respawn and re-entry.

## First-person and third-person cameras

Implemented for review. C switches between a stable eye-level first-person camera and the third-person shoulder camera. The game options offer both choices and persist the selected view. V changes shoulders in third person. First person uses Bob's existing arms and world rifle, with the local head and neck hidden after animation sampling. The captured shot still uses the displayed camera and the real muzzle from that same pose.

Review standing and crouched views, zoom, repeated switches, options Apply and Back, respawn, and both shoulder positions. Check wall obstruction and recovery in both perspectives and confirm that other clients see the complete character. See the [integration controls](../integrations/Unity/README.md).

### Equipped skill HUD

The authored Q slot and its display logic are retained for future use. Live clients do not subscribe or show this slot. The character suite exercises rejected casts, shared dash cooldown, death, and respawn.


## 3대3 PvP 팀 데스매치 구현 계획 (2026-12-08)

서버·클라이언트·맵 작업 브랜치는 `feat/three-v-three-match`다. 기존 캐릭터 선택에서 팀전에 입장해 실제 서버와 다섯 분 경기를 끝까지 진행할 수 있다. 단계별 구현과 검증 결과는 아래에 기록했다.

### 첫 테스트 규칙 제안

- 블루 3명, 레드 3명. 기존 메뉴에서 모드와 캐릭터를 선택한 뒤 서버가 팀을 배정한다. 캐릭터 중복을 허용하고 경기 중 팀과 캐릭터를 고정한다. 공통 이동·사격 및 캐릭터별 체력·이동 속도를 사용하며 장착 스킬은 비워 둔다.
- 여섯 명의 월드 입장이 완료되면 3초 카운트다운 후 시작한다. 대기 중에는 전투 입력을 차단한다. 카운트다운 중 이탈하면 대기로 되돌리고 예약만 된 좌석은 시작 인원에서 제외한다.
- 카운트다운이 끝나면 서버 기준으로 5분간 플레이한다. 상대 처치 1회당 팀 1점을 누적하며 점수에 따른 조기 종료는 없다. 서버는 마지막 플레이 틱까지 확정한 처치를 집계해 결과를 한 번만 확정한다. 팀 총처치 수가 더 많은 팀이 승리하고 동률이면 무승부다. 아군은 사선을 막고 아군 사격은 피해·어시스트·명중 보상을 발생시키지 않는다.
- 기존의 사망 후 5초 리스폰과 리스폰 후 3초 보호 규칙을 사용한다. 진행 중 빈자리에 새 플레이어를 투입하지 않고 남은 인원끼리 계속한다. 한 팀 전원이 이탈하면 기권패, 양 팀이 모두 비면 방을 정리한다. 개인 재접속 복구는 후속 범위다.

### 구현 순서와 통과 기준

| 단계 | 변경할 부분 | 통과 기준 |
| --- | --- | --- |
| 1. 모드별 방 입장 | RoomManager와 방 설정에 팀전 모드 및 정원 6명을 추가한다. TCP 연결 시점의 기존 일반전 예약과 팀전 입장 요청을 구분한다. 팀전 요청에서 좌석을 원자적으로 확보하고 서버 월드가 확정한 소속을 클라이언트에 돌려준다. | 동시 7명 중 한 방에는 정확히 6명, 팀별 3명만 배정된다. 중복 요청·타임아웃·이탈로 유령 좌석이 생기지 않고 일반 방과 9봇 연습전도 통과한다. |
| 2. 경기 상태와 동기화 | GameWorld의 고정 틱에서 대기, 카운트다운, 진행, 종료를 관리한다. 팀전 전용 입장·경기 상태 메시지에 경기 ID, 팀 명단, 단계, 팀 점수, 서버 기준 종료 시각, 결과를 담는다. 기존 이동·캐릭터 스냅숏은 재사용한다. | 5명으로 시작하지 않고 6번째 입장 후 한 번만 시작한다. 이탈 시 카운트다운이 취소되고 여섯 클라이언트가 동일한 경기 상태를 복원한다. |
| 3. 팀 스폰 | 첫 팀전 맵은 Atrium으로 고정한다. Atrium 스폰 16개에 팀별 8개씩 배정한다. 기존 마커에 팀과 방향을 지정하고 로더와 내보내기 경로에서 보존한다. 팀마다 적어도 3개의 유효한 시작점을 검증한다. 리스폰은 아군 영역에서 점유·충돌을 피하고 적 시야와 거리를 평가한다. 안전한 자리가 모두 점유된 경우 다음 틱에 재시도한다. | 6명이 겹치지 않고 각 팀 방향을 보고 시작한다. 반복 사망·동시 리스폰에도 적 기지나 원점에 잘못 생성되지 않는다. 일반전의 중립 스폰도 동작한다. |
| 4. 전투·점수·종료 | 기존 서버 명중·피해 경로에 팀 판정을 적용한다. 살아 있던 적이 사망으로 바뀐 시점에서 개인 K/D/A와 팀 점수를 갱신한다. 종료 후 전투·리스폰·점수를 고정하고 퇴장 후 방을 재사용할 때 경기 데이터를 초기화한다. | 아군 피격 및 아군 뒤 적, 적 처치·어시스트, 같은 틱의 복수 사격, 20처치 도달 후 경기 지속, 5분 종료 시 처치 수 우위·동률, 종료 직전 처치 반영과 종료 후 점수 고정, 기권, 연속 두 경기를 검증한다. |
| 5. Unity 화면 | 기존 MatchMenuCanvas에 모드 선택·대기 인원·결과 패널을, CombatHUD에 양 팀 점수와 남은 시간을 미리 배치한다. 캐릭터 고유 색은 유지하고 이름표와 아군/적군 표식으로 팀을 구분한다. 서버가 보낸 팀과 결과를 표시한다. | 동일 캐릭터를 고른 팀원과 상대를 구분할 수 있다. 대기부터 결과·메뉴 복귀까지 진행되고 Q 슬롯은 숨김 상태다. |
| 6. 통합 플레이테스트 | 실제 서버에 MockClient 6개를 연결해 전체 경기 흐름을 자동화한다. Unity 2개와 MockClient 4개로 양 팀의 화면, 입력, 피격, 리스폰, 결과를 비교한다. | 양 팀 화면과 서버의 팀 명단·점수·결과가 일치하고 두 번째 경기 점수는 0:0이다. 기존 매치메이킹·캐릭터·9봇 연습전 회귀 테스트도 통과한다. |

### 단계별 검증 기록

| 단계 | 구현 및 관찰 결과 |
| --- | --- |
| 1~2 | 동시 입장 요청 7건에서 6건만 성공했다. 한 명이 카운트다운 중 나가면 대기 상태로 돌아갔고 빈자리를 채우자 같은 경기에서 3초 카운트다운이 다시 시작됐다. |
| 3~4 | Atrium에서 여섯 명이 자기 팀의 서로 다른 마커에 생성됐다. 아군 명중 시 체력 유지, 적 처치와 팀 스폰 부활, 무승부, 기권 및 다음 경기 초기화를 검증했다. 별도 0대0 경기에서 마지막 서버 틱에 적을 처치하자 여섯 세션 모두 1대0 블루 승리를 받았다. |
| 5~6 | Windows Unity 플레이어 두 개와 MockClient 네 개로 캐릭터 선택, 양 팀 HUD, 5분 전투, 결과 표시, 메인 메뉴 복귀를 검증했다. MockClient 여섯 개로 치른 두 경기에서는 20처치를 넘긴 후에도 5분 종료 시점까지 진행됐다. |

자세한 실행 방법은 [테스트 문서](Testing.md), 실측 결과는 [12월 8일 개발 기록](devlog/2026-12-08.md)에 있다. 서버 인스턴스 하나가 동시에 제공하는 팀전 방은 한 개다.

### Local judging branch
Run one local 3v3 match per launch with five mock clients and a manually controlled Windows player. The host and six-seat startup are verified. Manual Unity acceptance is pending.
