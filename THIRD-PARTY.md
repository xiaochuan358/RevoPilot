# 上游组件与许可

RevoPilot 是独立的社区项目。BepInEx、UnityDoorstop 及其他上游组件归各自的作者所有，沿用各自的许可。

## BepInEx 版本

发布页提供 [BepInEx 官方构建站](https://builds.bepinex.dev/projects/bepinex_be) 的 Unity IL2CPP Windows x64 构建 793，按原始字节分发，未打入本机配置、缓存、互操作库或游戏文件。

- [官方原包](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip)
- SHA-256 `5b63d7d0e92a2448ccd13b738ff95ff1cc1026c6d718555d4df8e6c824953ac4`
- [BepInEx 源码及构建脚本](https://github.com/BepInEx/BepInEx/tree/dbc82f05b8ea34833de5b6a723eb60dd8398e0b1) · [LGPL 2.1](https://github.com/BepInEx/BepInEx/blob/dbc82f05b8ea34833de5b6a723eb60dd8398e0b1/LICENSE)
- [UnityDoorstop 4.6.0](https://github.com/NeighTools/UnityDoorstop/tree/v4.6.0) · [Il2CppInterop 1.5.3](https://github.com/BepInEx/Il2CppInterop/tree/dbda1cb353b0f4253345dc45136d170b9e50a5a0)

同一[发布页](https://github.com/xiaochuan358/RevoPilot/releases/tag/v0.3.5)中的 `Framework-sources-and-notices.zip` 提供上述三个库对应的源码、构建文件及第三方许可文本。框架和插件分开提供，可以独立替换或重新编译。保留各上游许可赋予的调试、修改、替换和重新链接权利。各组件按现状提供，不提供担保。

## 其他上游项目

- [HarmonyX](https://github.com/BepInEx/HarmonyX) · [Harmony](https://github.com/pardeike/Harmony) · [MonoMod](https://github.com/MonoMod/MonoMod) · [Mono.Cecil](https://github.com/jbevain/cecil)
- [Dobby](https://github.com/BepInEx/Dobby/tree/v1.0.5) · [AsmResolver](https://github.com/Washi1337/AsmResolver) · [Cpp2IL](https://github.com/SamboyCoding/Cpp2IL/tree/558ddd98642010897d54316b51fbaa7889fda093)
- [AssetRipper.CIL](https://github.com/AssetRipper/AssetRipper.CIL) · [AssetRipper.Primitives](https://github.com/AssetRipper/AssetRipper.Primitives) · [Iced](https://github.com/icedland/iced) · [Disarm](https://github.com/SamboyCoding/Disarm) · [Capstone.NET](https://github.com/9ee1/Capstone.NET) · [SemanticVersioning](https://github.com/adamreeve/semver.net)
- [.NET Runtime](https://github.com/dotnet/runtime) · [BepInEx mini CoreCLR](https://github.com/BepInEx/dotnet-runtime)

游戏名称仅用于说明兼容性。游戏本体与游戏生成的程序集均需用户自行提供。
