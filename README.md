<div align="center">

  <h1>Navex</h1>
  <h5>强大、高性能、低占用且设计现代化的自动导航寻路插件</h5>
  <img src="Resources/icon.png" alt="Navex Logo" width="180" />

<p>
  <a href="https://github.com/AtmoOmen/Navex/releases"><img alt="Latest Release" src="https://img.shields.io/github/v/release/AtmoOmen/Navex?display_name=release&label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&style=for-the-badge" /></a>
  <a href="https://github.com/AtmoOmen/Navex/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/AtmoOmen/Navex/total?label=%E7%B4%AF%E8%AE%A1%E4%B8%8B%E8%BD%BD&style=for-the-badge" /></a>
  <a href="https://discord.gg/MDvv8Ejntw"><img alt="Discord" src="https://img.shields.io/badge/Discord-5865F2?logo=discord&logoColor=white&style=for-the-badge" /></a>
</p>

</div>

## 核心特色

- **外置进程构建**：由独立进程 `Navex.Worker` 隔离执行导航构建，降低游戏主进程卡顿与 GC 压力；地面就绪即用，支持地面/飞行重叠构建，无感且高速。
- **紧凑压缩缓存**：采用定制 `Zstd` 压缩 `.nvx` 缓存格式，附带签名校验与自动过期清理，二次进图即读即用。
- **高效复用增量构建**：地面导航按瓦片切分并以内容哈希标识，只重建受影响的瓦片；各种节日任务等带来的地图变化都只需要增量更新而非整图重建，存储体积更小、构建更高效。
- **地/空/水混合全模式寻路**：统一覆盖地面、飞行与潜水三层空间，支持跳跃、起降、入水/出水与传送等动作衔接，全流程混合规划。
- **可拓展区域定制与可视化编辑**：支持注册自定义导航修正规则，并提供可视化区域编辑器，支持碰撞查看、补丁编辑与实时预览。
- **模块化 IPC**：按职责拆分正交接口分组，支持多线程异步规划任务生命周期、会话纪元校验与调用耗时追踪。
- **开箱即用体验**：提供现代化界面与完整调试工具，集成“基本情报”界面状态栏与快捷操作、3D 路径可视化、卡住检测重试，以及7种界面语言。

## 下载使用

1. 打开 **Dalamud 设置 - 插件 - 插件仓库** 页面，填入以下仓库链接并保存：
   ```text
   https://plugins.atmoomen.top/pluginmaster.json
   ```
2. 打开 **Dalamud 插件** 界面，搜索并安装 `Navex`。
3. 使用 `/nx`（别名 `/navex`）打开主界面或执行导航指令。

## 常用指令

| 指令 | 说明 |
| --- | --- |
| `/nx` | 开关主界面 |
| `/nx help` | 查看指令帮助 |
| `/nx debug` | 开关调试台 |
| `/nx editor` | 开关区域编辑器 |
| `/nx mesh reload` | 从缓存重新加载导航数据（无缓存时自动构建） |
| `/nx mesh rebuild` | 忽略缓存，强制重新构建导航数据 |
| `/nx move <x> <y> <z> [hybrid\|ground\|flight] [tol=<值>]` | 移动至指定世界坐标 |
| `/nx move flag [hybrid\|ground\|flight] [tol=<值>]` | 移动至当前地图旗标位置 |
| `/nx move target [hybrid\|ground\|flight] [tol=<值>]` | 移动至当前目标位置 |
| `/nx move focus [hybrid\|ground\|flight] [tol=<值>]` | 移动至焦点目标位置 |
| `/nx move pause` / `resume` / `stop` | 暂停 / 恢复 / 停止当前移动 |

可选参数说明：模式支持 `hybrid`（默认，按当前区域自动在地面/飞行/潜水间切换）、`ground`（仅地面）与 `flight`（仅飞行），`tol=<值>` 用于指定终点允许的到达容差。

## 架构概览

项目基于 `.NET 10`，将核心导航算法与游戏宿主解耦，便于独立维护与验证：

| 模块 | 职责 |
| --- | --- |
| `src/Navex` | Dalamud 插件宿主、游戏状态对接、运行时调度、可视化界面、区域定制与区域编辑器 |
| `src/Navex.Core` | 独立于游戏宿主的导航核心库，包含构建管线、`.nvx` 编解码、空间数据结构与混合规划器 |
| `src/Navex.Worker` | 独立的外置构建进程，通过命名管道接收构建清单并回传阶段结果与进度 |
| `src/Navex.Tests` | 覆盖几何计算、构建与序列化、导航引擎与离线基线的测试项目 |
| `src/DotRecast` | 底层导航网格构建与查询库 |

## IPC 接口概览

所有对外接口均以 `Navex.` 为前缀，按功能分组提供：

| 分组 | 接口 | 说明 |
| --- | --- | --- |
| `Nav.*` | `SessionEpoch`、`IsReady`、`IsGroundReady`、`IsFlightReady`、`IsFlightSupported`、`IsBuilding`、`GroundProgress`、`FlightProgress`、`Reload`、`Rebuild` | 会话纪元、就绪状态、构建进度与重载/重建控制 |
| `Query.Ground.*` | `NearestPoint`、`Contains`、`IsConnected`、`HasLineOfSight`、`RandomPoint` | 地面导航空间查询 |
| `Query.Flight.*` | `NearestPoint`、`Contains`、`IsConnected`、`HasLineOfSight`、`RandomPoint` | 飞行导航空间查询 |
| `Query.*` | `IsUnderwater`、`IsOpenSky`、`ResolveWorldXZ`、`ResolveFlag` | 环境状态判定与坐标/旗标解析 |
| `Plan.*` | `Create`、`Cancel`、`GetInfo`、`Release` | 异步规划任务创建、取消、状态查询与资源释放 |
| `Move.*` | `Execute`、`To`、`CurrentPlanID`、`Stop`、`SetPaused` | 执行指定规划或直接移动，并控制移动生命周期 |

具体参数签名与返回值约定以 [PluginIPC.cs](src/Navex/Integration/PluginIPC.cs) 为准。

## 许可证

本项目代码采用 [BSD-3-Clause License](LICENSE) 许可协议，允许自由使用、修改与再分发（包括开源、闭源与商业用途），但必须保留版权声明与项目原名署名。

有关项目名称、图标与衍生分发的命名要求，请参阅 [商标与命名政策](TRADEMARK.md)。

## 致谢与渊源

- 本项目最初灵感源自对 [awgil/ffxiv_navmesh](https://github.com/awgil/ffxiv_navmesh)（原作者 `veyn`）的本地化与改进（见 [AtmoOmen/ffxiv_navmesh-cn](https://github.com/AtmoOmen/ffxiv_navmesh-cn)）。现为底层架构、构建管线、寻路算法与对外 IPC 均完全不同的独立项目。
- 导航网格构建与查询基于 [DotRecast](src/DotRecast/LICENSE.txt)（zlib License）。

## 免责声明

- 本项目为第三方工具，与 `SQUARE ENIX`、`盛趣游戏` 均无附属关系。
- 使用任何第三方工具都可能伴随潜在风险，请自行评估并承担后果。
- 项目以社区维护为主，不承诺对所有环境、所有外部服务异常都提供即时支持。

---

<div align="center">
  <sub>Final Fantasy XIV © SQUARE ENIX CO., LTD. / 盛趣游戏。<br />本项目仅为社区维护的第三方工具</sub>
</div>
