# Third-Party Notices

Navex 自有代码按仓库根目录 [LICENSE](LICENSE) 中的 PolyForm Noncommercial License 1.0.0 发布。以下第三方组件不因包含、引用或与 Navex 一同分发而改变其原有许可证；使用和分发这些组件时，还必须遵守各自的条款。

## 运行时组件

| 组件 | 用途 | 许可证 |
| --- | --- | --- |
| [DotRecast](https://github.com/AtmoOmen/DotRecast) | 导航网格构建与查询 | zlib License |
| [Microsoft.Extensions.DependencyInjection](https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection) | 依赖注入 | MIT License |
| [SharpDX.D3DCompiler](https://www.nuget.org/packages/SharpDX.D3DCompiler)、[SharpDX.Direct3D11](https://www.nuget.org/packages/SharpDX.Direct3D11)、[SharpDX.Mathematics](https://www.nuget.org/packages/SharpDX.Mathematics) | Direct3D 互操作与数学类型 | MIT License |
| [ZstdSharp.Port](https://www.nuget.org/packages/ZstdSharp.Port) | Zstd 压缩与解压 | MIT License |

### DotRecast

Copyright (c) 2015 Mikko Mononen memon@inside.org, Piotr Piastucki, choi ikpil ikpil@naver.com

DotRecast 按 zlib License 发布。完整条款见子模块中的 `src/DotRecast/LICENSE.txt`。分发包含 DotRecast 源码的版本时，不得删除或修改该声明；修改过的源码版本必须明确标示为修改版。

### Microsoft.Extensions.DependencyInjection

Copyright (c) .NET Foundation and Contributors

按 MIT License 发布。

### SharpDX

Copyright (c) 2010-2014 SharpDX - Alexandre Mutel

按 MIT License 发布。

### ZstdSharp.Port

Copyright (c) 2021 Oleg Stepanischev

按 MIT License 发布。

## 构建与测试组件

以下组件仅用于构建或测试 Navex，不作为 Navex 运行时功能的一部分分发；其使用仍受各自条款约束。

| 组件 | 许可证 |
| --- | --- |
| Dalamud.CN.NET.Sdk / Dalamud | 以其项目发布条款为准 |
| Microsoft.NET.Test.Sdk | MIT License |
| xunit、xunit.runner.visualstudio | Apache License 2.0 |

## 项目渊源

Navex 最初起源于对 [awgil/ffxiv_navmesh](https://github.com/awgil/ffxiv_navmesh)（原作者 `veyn`）的本地化与改进，但当前 Navex 代码已完全重写，不包含 ffxiv_navmesh 的代码。此处仅作项目渊源致谢；相关项目的名称与权利归其各自权利人所有，Navex 的许可证不授予任何第三方项目的权利。

## 商标与游戏素材

FINAL FANTASY XIV、SQUARE ENIX 及相关名称和标志归其各自权利人所有。Navex 是社区维护的第三方工具，与 SQUARE ENIX、盛趣游戏均无附属、授权或背书关系。
