# Fika Modding & Networking Guide for AI Agents

When **contributing to Fika-Plugin itself**, read **[.github/CONTRIBUTING.md](.github/CONTRIBUTING.md)** first for code formatting rules, the AI contribution policy, and pull request guidelines.

When writing or reviewing **external Fika-compatible mods** against `Fika.Core.dll` for SPT 5.0 (IL2CPP), read the full skill reference before writing any networking or inventory code:

- **[.agents/skills/fika-modding/SKILL.md](.agents/skills/fika-modding/SKILL.md)** — Complete, self-contained Fika networking & modding reference (can also be copied directly into external mod repos as an Agent Skill).

## Critical Rules (Summary)

1. **NEVER** implement `IGenericPacket`, `IPlayerPacket`, or `IFirearmPacket` for custom mod packets — those are Fika-internal closed-enum dispatch paths. Use `INetSerializable` (or `INetReusable` for frequent collection packets).
2. **NEVER** bypass `EFT.Player.InventoryController.Execute` — `FikaServer` is authoritative over inventory operations; direct mutation causes desync. For custom inventory actions, implement an EFT `InventoryOperationDescriptor` + `AbstractOperation` and register the descriptor with `EFTSerializationExtensions.RegisterPolymorphicType` (see the `MergeConsumables` pattern in `SKILL.md`).
3. **NEVER** reference upstream `LiteNetLib` — use Fika's embedded `Fika.Core.Networking.LiteNetLib` and `Fika.Core.Networking.LiteNetLib.Utils`.
4. **ALWAYS** register every custom packet on both `FikaServer` and `FikaClient` inside `FikaNetworkManagerCreatedEvent`.
5. **NEVER** re-broadcast from the server callback when a client sent with `broadcast: true` (the server already auto-forwards `broadcast: true` packets to all other clients).
6. **NEVER** spam packets every `Update()` — throttle with `ThrottledMono` and interpolate with `PlayerSnapshotter<T>` + `NetworkTimeSync.NetworkTime`.
7. **ALWAYS** guard rendering/UI/local-player code against Headless hosts (`FikaBackendUtils.IsHeadless`).
8. **NEVER** use `Singleton<IFikaNetworkManager>`. Nothing creates it on SPT 5.0. Use `FikaGlobals.NetworkManager`.
9. **ALWAYS** give classes that derive from a game or Unity class a public `IntPtr` constructor. Packets do not need one.
