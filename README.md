# 共享车库 Shared Garage（GTA V 增强版 / Story Mode）

给《GTA V》线下模式加一个**三个主角共用**的车库：任何地点存车，任何地点叫车，随时还车。

麦克存的车，富兰克林打开菜单就能看到并叫出来；崔佛也一样。改装、车漆、车牌全部跟着走。

> **仅限单机（Story Mode）。** 不要在任何线上模式使用脚本类 mod，账号风险自负。

---

## 快速开始

需要三个前置组件，本 mod 不带它们：

- **Script Hook V**
- **ScriptHookVDotNet 3**，3.6 以上（本文在 3.9.0 上实测）
- **LemonUI 2.0**，必须选 SHVDN3 版本：<https://github.com/LemonUIbyLemon/LemonUI/releases>

然后在 [Releases 页](https://github.com/2316582545X/gta5-shared-garage/releases) 下载 `CarShare.dll`：

1. 把 `CarShare.dll` 放进 `Grand Theft Auto V Enhanced\scripts\`
2. 进游戏，按 **F6**；手柄按 **LB + A**
3. 第一次运行会自动生成 `scripts\CarShare\garage.txt`

### 配套网页图鉴

收录 898 台车，每台带实拍图、极速、圈速、驱动形式、座位数，可按分类筛选。在线版：

<https://2316582545x.github.io/gta5-shared-garage/>

也可以直接用仓库里的 `docs/index.html`：单文件，双击就开，断网也能用。

**和刷车器怎么配合**：在图鉴里点「复制刷车串」，复制到的是 `carshare:<model>`；进游戏按 **F7**，选底部的「从剪贴板刷车」；确认页会摆出实车模型，核对后点 `✓ 确认刷出`。刷车器只认剪贴板，不提供手打车型搜索。

### 从源码编译

用 .NET Framework 4.x 自带的 csc，不需要装额外 SDK：

```powershell
.\build.ps1 -GameDir "E:\Games\GTAVEnhanced" -LemonUI "E:\Games\GTAVEnhanced\scripts\LemonUI.SHVDN3.dll"
```

等价的命令行写法：

```powershell
$GameDir = "E:\Games\GTAVEnhanced"
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:library `
  /out:CarShare.dll `
  /reference:"$GameDir\ScriptHookVDotNet3.dll" `
  /reference:"$GameDir\scripts\LemonUI.SHVDN3.dll" `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
  src\CarShare.cs
```

---

## 功能

- **车库**：F6 存车、叫车、换车、修复、归还、删除；换车时自动先存旧车；出库一律修好；存档是纯文本 `garage.txt`
- **浏览**：分类视图（汽车 / 摩托 / 飞行器 / 船艇）、按品牌浏览、最近使用排序、收藏单独一页、选中即生成实体车预览
- **改装**：50 个改装槽完整还原，支持自定义 RGB 车漆、一键满改（已满改不重复扣钱）、改装件默认解锁（不写存档）、防护等级
- **刷车器（F7）**：独立一页，只认剪贴板里的 `carshare:<model>`；确认页确认并扣钱后才刷出；一次复制多台会先让你挑；保留本次游戏刷过的最近 6 台
- **收费**：叫车、修复、改件、满改、涂装、刷车都从现金里扣；价格写在 `settings.txt`，改 0 就是免费
- **其它**：GPS 图标按车型和车主着色、全图唯一（同一台车不会出现两份）、按路网落位、LB + A 开菜单、`realnames.txt` 真名映射

<details>
<summary>逐版变更细节（v1.1 ~ v1.14，点击展开）</summary>

> 注：1.14.4 起「氮气：开 / 关」这一菜单行已移除——氮气与涡轮解耦，任何车都能喷，跟改装无关。以下为历史条目，涉及该行的描述已不适用。

- **F6 菜单**：存车 / 叫车 / 换车 / 修复 / 归还 / 删除当前车 / 重读
- **手柄也能开（1.3.0 / 1.4.2 改键）**：**LB + A** 打开菜单，同时保留键盘 F6。键位写在 `settings.txt`：`padmod` 支持 LB / RB / LS / RS / BACK / START / NONE，`padkey` 支持 UP / DOWN / LEFT / RIGHT / A / B / X / Y，改完重开游戏生效。十字键在原版是电话、角色轮盘和电台，还会被菜单当成「往上翻」；Y 会触发原版下车，所以默认用 A。`padmod=NONE` 时退回游戏自带的 PhoneUp 判定，适配非 XInput 手柄（如原生 DualSense）
- **当前车辆页（1.8.0 / 1.9.0 调序）**：主菜单第 2 项是 `当前车辆：车名 车牌`，回车进二级页，顺序为 ☆收藏本车 / 保存 / 回收 / 修复 / 展示 / ⚠ 危险操作 / ← 返回车库（返回固定放最末）。手柄 **B** 或鼠标右键随时回上一级，在主菜单上按一次就直接关菜单
- **收藏车辆独立一页（1.8.0）**：收藏的车不再铺在主菜单顶上，主菜单只留一行 `★ 收藏车辆（N）`，回车才展开列表，和摩托 / 飞行器 / 船艇一样是两级结构
- **展示页（1.8.0 / 1.9.0 扩成三级）**：当前车辆 → 展示 → ①部件（逐个开关驾驶门、副驾门、左右后门、引擎盖、后备箱，另有全部打开、全部关上）②引擎（原地打着 / 熄火）③车灯（开 / 关）④敞篷（收起 / 升起，非敞篷车自动置灰）
- **改装件默认解锁（1.9.0）**：不用再手动点。每次坐进一台车（以及每次从车库刷车）都自动补一次改装套件，改装店里因套件缺失而灰掉的引擎最高级、尾翼、涡轮等部件默认可用
- **一键满改（性能 + 防御，1.10.0，1.14.3 加涡轮并防重复扣钱）**：在当前车辆页一行搞定引擎、刹车、变速箱、涡轮、装甲五件套顶满，外观件和涂装原样保留；没有对应槽位的车（坦克、犀牛这类无套件车）显示「无」，不会报错。**已经全顶满的车再点一次不再扣钱**，只提示「这台车已经满改了」
- **防护等级（1.10.1）**：关 / 防爆 / 防爆+防弹三档，**只对当前这台实体生效，不写存档、收车即失效**（叫车时不会自动恢复）；只保机体不保驾驶员，撞地撞楼照样损坏
- **飞机涂装 / 颜色（1.10.0）**：只有固定翼和直升机出现这一行。涂装走 48 号槽，颜色是「色系 → 具体色」两级色板（9 个色系、68 个颜色，主色、副色、珠光都能选），汽车不显示这一项
- **删除改为单次触发（1.10.0）**：以前进危险操作页有 900ms 冷却，而 `Enabled` 在菜单构建时就已固定，导致那一项永远是灰的（点了没反应）。现在去掉冷却，默认**按一次直接删**；`settings.txt` 里写 `deleteconfirm=1` 才改成「再按一次才真删」
- **删除只有一个入口（1.7.0 起）**：只能从「当前车辆 → ⚠ 危险操作」进入，坐进库里那台车才能点；确认后再按一次确认，删记录、删世界实体、删地图图标三件事一起做。1.10.0 起不再有冷却和 3 秒窗口
- **开菜单不会误触发第一项（1.6.1）**：菜单第 0 行固定是灰色占位行 `↑↓ 选择 · 回车 使用`，开菜单那一下的确认键会被它吃掉，不会一开菜单就把第一台车叫出来
- **开菜单光标永远在第一行（1.4.0）**：打开后 250 ms 内压住方向输入，并把光标固定在第一行
- **分类视图（1.4.0）**：F6 一打开就是全部汽车，平铺直选；摩托·两轮 / 飞行器 / 船艇作为入口排在菜单最上面，回车进入该类视图，第一行是 `← 返回车库`。不用 LemonUI 子菜单，键鼠和手柄都能进
- **刷车器（1.14.2）**：F7 独立页，和 F6 车库完全不重叠；只认剪贴板，确认页摆出实体模型并列出车型、分类、模型名、刷车费与付款后余额，点 `✓ 确认刷出` 才扣钱。一次复制多台会先列一页让你挑。页底有「再刷一次（本次游戏刷过的）」，最多 6 台。目录数据读 AutoCatalog 的 `site_catalog.json`（898 台），没装也能刷，只是缺中文名、分类和目录价。F6 与 F7 互斥，ESC 或手柄 B 只关当前这一页并收掉预览车
- **收费（1.14.0）**：叫车、修复、每改一个外观件、一键满改、飞机涂装换色、刷车，都从**当前角色的现金**里扣；钱不够直接拦下并提示还差多少，失败不扣钱
- **最近使用排序（1.14.0）**：叫过或存过的那台立刻排到本类最前，越久没动的越靠下；「收藏车辆」页也按这个顺序排。老记录没有时间戳，第一次用之前保持原文件顺序
- **收藏（1.6.0 / 1.8.0 改为二级页）**：按单台车收藏，写进 `garage.txt` 每行的 `fv=1`，同型号两台车互不影响；收藏的车在分类视图和品牌视图里显示金色 `★`
- **按品牌浏览（1.5.0）**：主菜单有一行 `按品牌浏览（N 个品牌）`，回车进品牌一览——车库里出现过的品牌按字母序排，每行是 `品牌（台数）`；再回车只列这个品牌的车。多词品牌已单独处理（`Range Rover…` 归到 `Land Rover`），同一厂商不会分成两页
- **一行一台车，只显示车名**：不显示序号、车牌和角色标记，标题统一蓝色（光标所在行深蓝），右侧小字只留 `★`（当前这台）和 `在路上`
- **换车一个动作**：坐在车上点别的车，自动先把当前车存进库（或更新记录），再刷出目标车
- **点自己那台（带 ★）只刷新记录**：不换车，适合改完改装想立刻存
- **存车识别预览**：`存入 / 更新当前车` 这一行直接显示识别到的改装项数、主副漆和车牌，点之前就能核对
- **改装完整还原**：50 个改装槽加变体、6 类开关改装、车轮类型、车窗膜、涂装、胎烟、氖光、附加件、车牌样式
- **车漆还原**：主漆、副漆、珠光、轮毂、内饰，含自定义 RGB；写入顺序已避开「套件刷色」，并在下一帧补套一次，防止 GTA 吞掉同帧写入
- **车库出来的车一律修好**：整车修复、车身不脏、油满；另有 `修复当前车` 随时就地修
- **车型分组**：汽车 / 摩托·两轮 / 飞行器 / 船艇，菜单自动归类（依据 GTA vehicle class，取不到时按汽车处理）
- **实体预览（1.2.0）**：光标停在车名上，会在你右前方摆出这台车（无碰撞、冻结、车门锁死、开不走），看到的就是叫出来那台，改装和车漆一致；菜单里有一行开关，状态保存在 `scripts/CarShare/settings.txt`
- **叫车按路网落位（1.2.0）**：优先落在 60 米内最近的可通车道路节点，并顺道路方向摆正车头；不再是「正前方 9 米」的盲放，避免落在屋顶、围栏后、水沟或半空。落点离你超过 8 米会在通知里给出距离
- **船自动找水面**：400 米内螺旋搜索最近的水面生成，不会落在陆地上
- **飞行器**：直升机和固定翼在前方 24 米、抬升 4 米处生成后再落地，避免砸头
- **GPS 图标**：叫出的车在地图上全图可见，图标按车型（车 / 摩托 / 直升机 / 固定翼 / 船），颜色按车主；还车、回收、销毁、删记录、实体消失、handle 被复用，都会自动清掉
- **全图唯一回收**：叫车时如果这台车已经在世界某处（例如另一个角色正开着），先收回再重刷，全图不会出现两台同车牌
- **真名映射（1.3.0）**：可选载入 `scripts/CarShare/realnames.txt`（一行 `模型哈希<TAB>真实车名`），菜单标题用真实车名，副行保留游戏内置中文名；没有这个文件就照旧用游戏中文名
- **纯文本存档**：`scripts/CarShare/garage.txt`，一台车一行，可以手改、备份、分享

</details>

---

## 用法

1. 坐进一辆车，按 F6（手柄：按住 LB 点 A）。第一行是入库项：新车显示 `存入当前车（新车入库）`，已在库里的显示 `更新当前车记录`；描述行会预告这次存进去的改装件数和车漆
2. 之后在任何地方按 F6，选一台车，车就刷在面前
3. 坐在车上选别的车就是换车，当前车自动进库
4. 车撞坏了，用 `修复当前车`，或者先还回去再叫一台
5. 想收走车但保留记录，用 `归还当前车`
6. 彻底不要了：坐进这台车，进 `删除当前车（记录 + 车辆）`，再按一次 `⚠ 确认销毁`
7. 嫌预览碍事：在菜单里点 `车辆预览：开 / 关`，关掉后完全不生成实体车
8. 看摩托 / 飞行器 / 船：从菜单最上面的分类入口进入，第一行 `← 返回车库` 退回来
9. 按品牌看：主菜单 `按品牌浏览（N 个品牌）` 回车，选品牌，只列这个品牌的车；`← 返回品牌一览` / `← 返回车库` 逐级退回

> 叫车时如果附近找不到路（野外荒地、码头、跑道），会退回「前方生成」。落歪了不用手动挪车：再叫一次同款，会自动回收旧实例并重新找位。

---

## 已知限制

- **固定翼**在街道上生成有概率卡住或撞路灯，建议只在机场附近叫
- **船**：400 米内没有水面时不会生成，不会把船丢在陆地上
- **武器化载具的武器**（暴君 MK II 的导弹、飞机的干扰弹等）不是改装槽，存不住；能存的是改装槽和颜色
- 车在未加载的远处区域时可能已被游戏回收，这种情况下「全图唯一」这一步会静默跳过
- 实体预览是真实生成的载具（已关碰撞、冻结、锁门）：在闹市开着菜单站久了，周围刷出的交通车辆可能挤压它，动一下光标就会重刷
- 码头、机场跑道、野外土路的路网节点比较稀疏，这些地方可能落到较远的路上，通知里会给出距离
- 线上模式不支持，也不要在线上使用

---

## 配置与存档

### `scripts/CarShare/garage.txt`

UTF-8 无 BOM，一台车一行，字段之间用 `;` 分隔，例如：

```
v=-1848994066;p=NOS001;o=Michael;t=1765000000;lu=1765003600;cl=0;fv=0;mod=0:0:0,11:-1:0,18:5:0
```

- `v` 模型哈希，`p` 车牌，`o` 归属主角，`t` 入库时间，`mod` 改装槽（`槽号:值:变体`，逗号分隔）
- `cl` 是 GTA 的 vehicle class：8 / 13 为两轮，14 为船，15 / 16 为飞行器，其余按汽车处理
- `fv=1` 表示这台车进「收藏车辆」页，老记录没有这一项时按 0 处理
- `lu` 是最近使用的 unix 时间，叫车和存车时刷新，用来把刚用过的车排在最前；老记录按 0 处理，保持原文件顺序

### `scripts/CarShare/settings.txt`

UI 开关、键位和价格，缺项按默认值补齐：

```
preview=1        车辆预览开关
pad=1            手柄触发总开关（0 = 只认键盘）
padmod=LB        手柄组合键的修饰键：LB / RB / LS / RS / BACK / START / NONE
padkey=A         触发键：UP / DOWN / LEFT / RIGHT / A / B / X / Y（默认 A）
realname=1       菜单标题用 realnames.txt 里的真名（0 = 用游戏中文名）
deleteconfirm=0  删除要不要二次确认（1 = 再按一次才真删）

feecall=2000      叫车费
feerepair=3000    修复费
feemod=1500       每个外观改装件的费用
feemaxperf=30000  一键满改费
feepaint=1000     飞机涂装 / 换色费
feespawn=5000     刷车费（刷车器和从剪贴板刷车都按这个）
```

### `scripts/CarShare/realnames.txt`（可选）

一台车一行，`模型哈希<TAB>真实车名`，哈希是有符号 int32（joaat），例如：

```
-1848994066	Porsche Taycan
```

没有对应条目就回落到游戏内置名字。

---

## 数据来源与致谢

- **车型目录**（898 台车的车名、分类、售价）：来自游戏内模组 **AutoCatalog** 自带的 `site_catalog.json`，刷车器和网页图鉴读的都是这份文件。没有它，刷车器照样能按剪贴板里的模型名刷车，只是缺中文名、分类和目录价，网页图鉴也无法生成
- **极速、圈速、驱动、座位、质量、尺寸、特点**：取自公开资料 gtacars.net；**车型实拍图**取自公开图库 fivem-minimaps.com（在线引链，不随仓库分发）
- 网页图鉴是 AutoCatalog 目录的**离线浏览版**，不属于 AutoCatalog 官方，也不修改该模组的任何文件

---

## English

**Shared Garage** — a single garage shared by all three protagonists in GTA V Story Mode.

Press **F6** anywhere — or hold **LB and tap A** on a gamepad — to store the car you're driving, spawn any stored car next to you, return it, repair it, or destroy it for good. Mods (50 slots plus variations and toggle mods), wheel type, window tint, livery, tire smoke, neon, extras, plate style, and paint (including custom RGB) are all restored. Cars always come out of the garage fully repaired.

- One record per car, shared across Michael / Franklin / Trevor
- Only one copy exists in the world: spawning a car reclaims any other copy elsewhere
- GPS blips for every spawned car, colored per owner and iconed per vehicle class
- Cars spawn on the nearest drivable road node within 60 m; boats on the nearest water; aircraft ahead and above
- Live 3D preview: selecting a row spawns that very car next to you, with its saved mods and paint
- Category views for bikes / aircraft / boats, brand browsing, most-recently-used ordering
- Each action charges cash; prices live in `settings.txt` and can be set to 0
- Plain-text save file at `scripts/CarShare/garage.txt`

Requires Script Hook V, ScriptHookVDotNet 3 (>= 3.6) and LemonUI 2.0 (SHVDN3 build). **Story Mode only.**

---

## 支线记录

**[氮气支线 · N.O.S. Nitro Overdrive 调校记录](https://github.com/2316582545X/gta5-shared-garage/tree/nos-nitro-overdrive/docs/nos)**

记录了 CarShare 刷出的车不被 N.O.S. mod 认领、每次重新叫车就掉配置的问题，以及在 dll 层强制默认值的做法、四个坑和复现脚本。内容放在 `nos-nitro-overdrive` 分支，与本主线代码无关。

---

## License

MIT — see [LICENSE](LICENSE).
