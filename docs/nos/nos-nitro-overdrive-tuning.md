# GTA5 Enhanced · N.O.S. Nitro Overdrive System 1.9.7 调校记录

> 记录时间：2026-12-15
> 游戏版本：GTA V Enhanced 1.0.1158.13（线下模式，ScriptHookV 识别为 `VER_EN_1_0_1158_13`）
> Mod：N.O.S. – Nitro Overdrive System 1.9.7（ScriptHookVDotNet3 脚本，无源码）

---

## 一、目标

| 项 | 目标状态 |
|---|---|
| 火焰样式 | Plasma Jet（`SelectedFlameStyle = 3` = LegacyBlue 家族） |
| 火焰颜色 | Original（`SelectedFlameColor = 0`，实测为青色） |
| 火焰尺寸 | Large（`SelectedFlameSize = 2`） |
| 回充档 | Combined Overdrive（`RecoverySystemLevel = 3`） |
| 氮气瓶 | 180 单位（`BottleUpgradeLevel = 2`），新车满瓶 |
| 加装 | 免去改装店购买（`NosSystemInstalled = true`） |
| 价格 | 改装店全部 $0 |
| HUD | 左下角仅一行 `NITRO LEVEL`，右下角速度表（五条沉浸面板关闭） |
| 按键 | 喷气 CapsLock / 菜单 Ctrl+End（不改） |
| 脚本 | 禁止任何定时轮询脚本 |

约束：以上状态必须对 **CarShare 叫出的任意车辆**生效，而不只是对原生存档车辆生效。

---

## 二、核心问题：mod 不认领 CarShare 刷出的车

### 现象

在改装店把样式、回充改好后，重新叫车（或重启游戏）又回到默认值，`Vehicles.xml` 里的记录不断新增。

### 取证

同一台车在短时间内产生多条记录（`CreatedAt` 递增）：

```
泰勒斯   15:10:40  style=3 color=0 rec=3
瑞巴 GTS 15:14:23  style=3 color=2 rec=3
泰勒斯   15:15:12  style=3 color=2 rec=3
```

记录总数从 901 涨到 904，而游戏里并没有多出三台不同的车。

### 原因

`PersistentNitroVehicleRecord` 的身份字段（`StoryKey / StoryPlate / StoryConfidence / StoryCopyOf / ActivePersonalVehicleId / CustomerRegistered`）是为**游戏原生个人载具**设计的。CarShare 用 `CREATE_VEHICLE` 刷出的临时实体不具备这些身份，`PersistentNitroRegistry.TryBind` 全部匹配失败，于是每次 spawn 都走 `Register` 新建一条默认记录。

已验证无效的常规手段：

- 手工预置 898 条记录，并全量置 `CustomerRegistered=true`
- 绑定 `ActivePersonalVehicleId`
- 按 `ModelHash` / `Name` / `VehicleClass` / `Category` 匹配
- 改名成游戏内中文名、严格去重

结论：**只能在代码层强制新建记录的初始值**，改配置文件解决不了。

---

## 三、dll 补丁（核心改动）

目标文件：`<游戏目录>\scripts\N.O.S - Nitro Overdrive System.dll`（1,008,128 B）

工具：Mono.Cecil 0.11.5（PowerShell 加载 `netstandard2.0` 版本，不需要 dotnet SDK）

### 3.1 补丁一：往 `VehicleSimulationState` 构造函数注入默认值

在无参构造函数 `.ctor()` 的 `ret` 之前插入 19 组 `ldarg.0 / ldc.* / stfld` 序列，强制所有新建状态对象带上目标配置：

```
SelectedFlameStyle      = 3        // Plasma Jet
SelectedFlameSize       = 2        // Large
SelectedFlameColor      = 0        // Original（写死）
SelectedPlasmaColor     = 2
RecoverySystemLevel     = 3        // Combined Overdrive
BottleUpgradeLevel      = 2        // 180 单位
PurgeLevel              = 3
NosSystemInstalled      = true
CapacityUnits           = 180.0
ChargeUnits             = 180.0    // 新车满瓶
PurchasedFlameStyles    = 63
PurchasedFlameSizes     = 7
PurchasedBottleLevels   = 7
PurchasedRecoveryLevels = 3
PurchasedPurgeLevels    = 3
purchasedFlameColors    = 15 (Int64)
FlameSelectionOrigin    = "Explicit"
DefaultFlameStyleGrant  = 3
FlamePolicyVersion      = 1
```

效果：不管 mod 是复用旧记录还是新建记录，拿到的都是同一套配置。颜色写死为 Original，菜单里改成别的颜色后，下一次 spawn 会覆盖回 Original。

### 3.2 补丁二：17 个报价方法返回 0

把方法体整体替换为 `ldc.i4.0; ret`：

| 类型 | 方法 |
|---|---|
| `FlameColorPolicy` | `Price` |
| `FlameSizeCustomization` | `Price`、`Quote` |
| `FlameCustomization` | `Quote`、`ColorPrice`、`PlasmaQuote` |
| `NitroPass3Runtime` | `GarageQuote`、`PurgeQuote`、`BottlePrice`、`RecoveryPrice`、`Quote`、`QuoteFor`、`RecoveryQuoteFor` |
| `NitroServiceManager` | `QuotePurge`、`QuoteBottle`、`QuoteRecovery`、`Quote` |

菜单显示和扣款同源，所以店里的 COLOR $2,500 / SIZE $10,000 / PURGE $130,500 等全部变成 FREE。

### 3.3 踩坑记录

1. **不要改 dll 里的字符串资源。** 等长替换 UTF-16 提示文案会导致脚本约 17 秒后自行 `Abort()`。dll 里出现的 `integrity`、`modified` 只是 mod 的吐槽台词，不是完整性校验代码。
2. **不要手工构造 `List<T>.get_Item` 的 MethodReference。** 用 Cecil 手工 new 一个 `DeclaringType = GenericInstanceType` 的方法引用能写进去，但运行时解析失败，日志每帧刷
   `找不到方法:"NOSMod.PersistentNitroVehicleRecord System.Collections.Generic.List\`1.get_Item(Int32)"`，
   并伴随屏幕黄字 `N.O.S. could not save data. Check the log.`，所有保存功能失效。
   正确做法是走 `ImportReference(method, genericInstanceType)`，或者干脆避开泛型集合索引器——本方案选了后者：改构造函数。
3. **写 dll 前后都要校验。** Cecil 写失败会留下 0 字节文件；应先写临时文件，校验大小并 `Assembly.Load` 成功后再覆盖。
4. **XML 只能在游戏进程退出后改**，否则退出时会被内存状态覆盖写回。

---

## 四、配置文件改动

### 4.1 主 ini：`scripts\N.O.S - Nitro Overdrive System.ini`

```ini
[Simulator]
RequireNosPurchase = false    # 免逐车购买
NosSystemPrice     = 0        # 系统价格归零

[Controls]
NitroKey    = CapsLock        # 喷气键保持
MenuKey     = End
MenuModifier= Control
```

### 4.2 子 ini：`scripts\N.O.S - Nitro Overdrive System\Settings.ini`

```ini
[Simulator]
Mode         = Regenerating   # 由菜单 Ctrl+End 切换，不锁死
ImmersiveHud = False          # 关掉五条沉浸面板，只留左下角 NITRO LEVEL

[N2OResource]
Mode = Simulator              # 只接受 Infinite / Regenerating / Simulator
RechargeType = Combined
StuntAdminCommentary = False

[Visuals]
FlameSize  = Large
Style      = ...
```

注意：`[Visuals] FlameStyle` 能读到但**不参与渲染**，渲染只取每车记录。改样式必须落到 `Vehicles.xml` 或 dll 的构造默认值。

### 4.3 `Vehicles.xml`

- 路径：`scripts\N.O.S - Nitro Overdrive System\Vehicles.xml`
- 记录数：904
- 全部记录的 `State` 段统一为目标值（`SelectedFlameColor` 全量置 0）

---

## 五、HUD 与菜单对照

`Ctrl+End` 主菜单（N2O RESOURCE）可改：Mode / Tank Duration / Recharge Delay / Full Recharge / Recharge 组合，按 Enter 写回 ini 并提示 `Saved`。

改装店 `N.O.S. SYSTEM` 菜单可改：Recovery 档位、Flame Style（Crimson Jet / Street Backfire / Hybrid Burst / Plasma Jet / NVE Inferno / Short Fuse）、Flame Size、Solid/Gradient 颜色、Purge 档位。

不可改：HUD 开关、全局默认样式——这两项只能靠 ini 和 dll 默认值。

已核实的样式编号（`NitroFlameStyles.Values`）：

```
0 Off / 1 BlueNitrous / 2 BackfireOverdrive / 3 RedFire / 4 RocketFlame
5 CinematicHybrid / 6 LegacyBlue / 7 NveOriginal / 8 VortexRings / 9 VortexPulse / 10 ShortFuse
```

颜色编号（SOLID COLORS 顺序）：

```
0 Original / 1 Blue / 2 Red / 3 Green / 4 Yellow / 5 Orange / 6 Purple / 7 Cyan / 8 White
```

9 起是渐变。调色板命名规则为 `nos_fp_<family>_<color>`，例如 `nos_fp_blue_solidred`、`nos_fp_blue_solidcyan`、`nos_fp_nve_solidblue`。

---

## 六、备份链

| 备份 | 内容 |
|---|---|
| `*.dll.bak_orig` | mod 原始 dll |
| `*.dll.bak_ilpatch` | 原版（补丁前基线） |
| `*.dll.bak_broken_getitem` | 踩坑版（`List.get_Item` 无效引用） |
| `*.dll.bak_before_nocolor` | 颜色未写死版本 |
| `*.ini.bak_price0` | 改价格前 |
| `*.ini.bak_hud` | 改 HUD 前 |
| `Vehicles.xml.bak_unify` | 全量统一前 |
| `Vehicles.xml.bak_color0` | 颜色改 0 前 |

---

## 七、复现脚本

见同目录 `build_fixed.ps1`，流程是：

1. 从基线 dll 复制出工作副本
2. 用 Cecil 清零 17 个价格方法
3. 在 `VehicleSimulationState..ctor` 注入默认值（含 `SelectedFlameColor = 0`）
4. 写入临时文件 → 校验体积 → 输出

运行前提：`GTA5_Enhanced` 进程未启动。
