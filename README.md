# 共享车库 Shared Garage（GTA V 增强版 / Story Mode）

给《GTA V》线下模式加一个**三个主角共用**的车库：任何地点存车，任何地点叫车，随时还车。

麦克存的车，富兰克林打开菜单就能看到并叫出来；崔佛也一样。改装、车漆、车牌全部跟着走。

> **仅限单机（Story Mode）。** 不要在任何线上模式使用脚本类 mod，账号风险自负。

---

## 为什么不是又一个 Garage Extender

| | Garage Extender | Persistence Pro | 本 mod |
|---|---|---|---|
| 三人共用一本库 | 共享版局内不同步 | 看不到 GE 的车 | ✅ 实时同步 |
| 保存改装 / 车漆 RGB | 部分 | 部分 | ✅ 50 槽 + 变体 + 开关 + 自定义漆 |
| 把车**还回**车库 | ❌ | ❌ | ✅ 车离场、记录保留 |
| 同款车全世界只有一台 | ❌ | ❌ | ✅ 叫车时自动回收别处的同款 |
| 数据可手改 | 二进制 | 二进制 | ✅ 纯文本 `garage.txt` |

---

## 功能

- **F6 菜单**：存车 / 叫车 / 换车 / 归还 / 删除 / 重读
- **换车一个动作**：坐在车上点别的车 → 自动先把当前车存（或更新）进库，再刷出目标车
- **点自己那台（带 ★）= 只刷新记录**，不换车，适合改完改装想立刻存
- **改装完整还原**：50 个改装槽 + 变体、6 类开关改装、车轮类型、车窗膜、涂装、胎烟、氖光、附加件、车牌样式、车况、脏污
- **车漆还原**：主/副漆、珠光、轮毂、内饰，含自定义 RGB（写入顺序已针对套件刷色问题处理）
- **车型分组**：汽车 / 摩托·两轮 / 飞行器 / 船艇，菜单自动归类
- **船自动找水面**：400 米内螺旋搜索最近水面生成，不落陆地
- **飞行器**：直升机与固定翼在前方 24 米、抬升 4 米生成后落地，避免砸头
- **独一份回收**：叫车时如果这台车已经在世界某处（例如另一个角色正开着），先收回再重刷，全图不会出现两台同车牌
- **纯文本存档** `scripts/CarShare/garage.txt`，一台车一行，可手改、可备份、可分享

---

## 安装

1. 安装 [Script Hook V](http://www.dev-c.com/gtav/scripthookv/)
2. 安装 [ScriptHookVDotNet 3](https://github.com/scripthookvdotnet/scripthookvdotnet/releases)（3.6.0 以上，本 mod 在 3.9.0 实测）
3. 安装 [LemonUI 2.0（SHVDN3 版）](https://github.com/LemonUIbyLemon/LemonUI/releases)，把 `LemonUI.SHVDN3.dll` 放进 `scripts\`（需自行下载，本仓库不附带）
4. 把 `CarShare.dll` 放进游戏目录的 `scripts\`
5. 进游戏，按 **F6**

首次运行会自动创建 `scripts\CarShare\garage.txt`。

---

## 编译

需要 .NET Framework 4.x 的 csc（Windows 自带）：

```powershell
.\build.ps1 -GameDir "E:\Games\GTAVEnhanced" -LemonUI "E:\Games\GTAVEnhanced\scripts\LemonUI.SHVDN3.dll"
```

等价的手工命令：

```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:library `
  /out:CarShare.dll `
  /reference:"<游戏目录>\ScriptHookVDotNet3.dll" `
  /reference:"<LemonUI.SHVDN3.dll 路径>" `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
  src\CarShare.cs
```

---

## 用法

1. 坐进一辆车 → 按 F6
2. 车上这台还不在库里时，菜单第一行是 **`存入当前车（新车入库）`**
3. 之后在任何地方按 F6 → 选一台车 → 车刷在面前
4. 坐在车上选别的车 = 换车（当前车自动进库）
5. 想把车收走：坐进车里 → `归还当前车`（车消失，记录保留）
6. 想彻底删掉某台：`删除记录…`

---

## 已知限制

- **固定翼**在街道上生成有概率卡住或撞路灯，建议只在机场附近叫
- **船**：400 米内没有水面时不会生成（不会把船丢在陆地上）
- 车在未加载的远处区域时可能已被游戏回收，此时“独一份回收”会静默跳过
- 线上模式不支持，也不要在线上使用

---

## 数据格式

`scripts/CarShare/garage.txt`，UTF-8 无 BOM，一行一台车，`key=value;` 分隔：

```
v=<模型哈希>;p=<车牌>;...;o=<归属>;t=<入库时间>;cl=<车型大类>;mod=<槽号:值:变体, ...>
```

`cl` 为 GTA 的 vehicle class：8/13 两轮，14 船，15/16 飞行器，其余汽车。

---

## English

**Shared Garage** — a single garage shared by all three protagonists in GTA V Story Mode.

Press **F6** anywhere to store the car you're driving, spawn any stored car next to you, or return it. Mods (50 slots + variations + toggle mods), wheel type, window tint, livery, tire smoke, neon, extras, plate style, condition, and paint (including custom RGB) are all restored.

- One car record per model+plate, shared across Michael / Franklin / Trevor
- One instance worldwide: spawning a car reclaims any existing copy elsewhere
- Boats spawn on the nearest water surface within 400 m; aircraft spawn ahead and above
- Plain-text save file at `scripts/CarShare/garage.txt`

Requires Script Hook V, ScriptHookVDotNet 3 (≥3.6) and LemonUI 2.0 (SHVDN3). **Story Mode only.**

---

## License

MIT — see [LICENSE](LICENSE).