# 氮气支线（N.O.S. Nitro Overdrive 调校记录）

**这个分支不属于共享车库主线**，`main` 上的 CarShare 代码与本目录无关。放在单独分支，是为了不动主线，同时把一次完整的逆向调校过程留下来。

## 为什么会有它

共享车库（CarShare）用 `CREATE_VEHICLE` 刷出的临时载具没有「个人载具」身份，N.O.S. Nitro Overdrive 的身份匹配全部落空，于是每刷一台车就新建一条默认配置记录——改装店里刚设好的火焰样式、颜色、回充档，重新叫车或重启游戏就回到默认值。

配置层试过所有办法（预置记录、绑定 `ActivePersonalVehicleId`、按模型哈希匹配、改名去重）都不行，最后只能从 dll 的 IL 层强制新建记录的初始值。

## 目录内容

| 文件 | 说明 |
|---|---|
| `nos-nitro-overdrive-tuning.md` | 完整记录：目标配置、问题取证、原因分析、dll 补丁方案、踩坑、ini 与 `Vehicles.xml` 改动、样式与颜色编号表、备份链 |
| `build_fixed.ps1` | 复现脚本：用 Mono.Cecil 清零 17 个报价方法，并在 `VehicleSimulationState..ctor` 注入默认配置 |
| `lessons.md` | 可复用经验：什么时候必须动 IL、四个必踩的坑、值改完又回滚的排查顺序、怎么判断报错不是这次引入的 |

## 前置条件

- 游戏为 **GTA V Enhanced 线下模式**，N.O.S. Nitro Overdrive System **1.9.7**
- 需要 Mono.Cecil（`netstandard2.0` 版），PowerShell 5.1 以上
- 打补丁时游戏进程必须已退出

## 用法

```powershell
.\build_fixed.ps1 `
  -GameDir "E:\Games\GTAVEnhanced" `
  -Baseline "E:\Games\GTAVEnhanced\scripts\N.O.S - Nitro Overdrive System.dll.bak_ilpatch" `
  -Cecil "C:\path\to\lib\netstandard2.0\Mono.Cecil.dll"
```

脚本只产出新 dll（`-Output` 指定，默认 `fixed.dll`），**不会直接覆盖游戏文件**；校验通过后自行替换，并保留原始 dll 备份。

## 已知边界

- 颜色被**写死为 Original**（`SelectedFlameColor = 0`，游戏内显示为青色）：菜单里改成别的颜色，下一次 spawn 会被覆盖回来。这是刻意的，为了避免每次刷车都要重选。
- 火焰样式（Plasma Jet）、尺寸（Large）、回充档（Combined Overdrive）、瓶容量（180 单位）同样由构造默认值统一，菜单可临时改，重刷后回落到默认。
- 所有价格显示与扣款都归零，等同于改装店免费。
- 这个补丁只针对 CarShare 刷车这一条路径的掉配置问题；原生存档车辆不受影响。
