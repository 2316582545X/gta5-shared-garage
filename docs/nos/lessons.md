# 经验：无源码 SHVDN3 脚本的 IL 层改造，与"错误归属"的排查方法

这次调校（N.O.S. Nitro Overdrive 1.9.7）踩到的东西基本都能复用到别的无源码 GTA 脚本 mod 上。按"该不该动手 → 怎么动手 → 怎么确认是这次引入的"三层写。

---

## 一、先判断：这个问题能不能在配置层解决

配置层能生效的前提是**记录已经存在**。如果 mod 每次遇到新实体都 `Register` 一条新记录，配置里写什么都只对旧记录有效。

判断顺序：

1. 看 mod 的持久化文件有没有在"没新增车"的情况下持续增长（本次表现为 `Vehicles.xml` 从 901 涨到 904，而游戏里只有两台车）
2. 找状态类（本次是 `VehicleSimulationState`）和它的**无参构造函数**
3. 看记录的身份字段是否依赖游戏原生概念（`StoryKey`、`ActivePersonalVehicleId`、`CustomerRegistered`）。只要依赖，`CREATE_VEHICLE` 刷出来的临时实体就永远匹配不上

本次把配置层的手段全试过一遍，全部无效：预置 898 条记录、全量置 `CustomerRegistered=true`、绑定 `ActivePersonalVehicleId`、按 `ModelHash` / `Name` / `VehicleClass` 匹配、改名成游戏内中文名并严格去重。

**结论：当"默认值来自代码"时，改配置是徒劳的，只能改 IL。**

---

## 二、注入默认值，比改配置更彻底

在无参构造函数 `ret` 之前插 `ldarg.0 / ldc.* / stfld`，让每个新建状态对象一出生就带上目标配置。好处是**不关心 mod 走复用还是新建分支**——两条路拿到的都是同一套值。

本次注入 19 个字段：样式、尺寸、颜色、回充档、瓶容量、购买位、安装标志、容量与充能。单价相关的方法另外整体替换成 `ldc.i4.0; ret`（17 个），菜单显示与扣款同源，改完店里全部显示 FREE。

---

## 三、四个会让人白折腾一天的坑

### 1. 手工构造 `List<T>.get_Item` 的引用 = 运行时炸

用 Cecil 手工 new 一个 `DeclaringType` 是 `GenericInstanceType` 的 `MethodReference`，能写进 dll，但运行时解析不出来：

```
找不到方法:"NOSMod.PersistentNitroVehicleRecord System.Collections.Generic.List`1.get_Item(Int32)"
```

症状是日志每帧刷这行，屏幕黄字 `N.O.S. could not save data. Check the log.`，**所有保存功能失效**。

正确做法：`ImportReference(method, genericInstanceType)`。更省事的做法是**绕开泛型索引器**——本次改成注入构造函数，完全没碰集合。

### 2. 不要动 dll 里的字符串

等长替换 UTF-16 文案，脚本约 17 秒后自己 `Abort()`。dll 里出现的 `integrity`、`modified` 字样只是 mod 作者的吐槽台词，**不是完整性校验代码**，别被它带偏方向。

### 3. Cecil 写失败会留下 0 字节文件

必须先写临时文件，校验体积（本次阈值 500 KB，原文件约 1 MB），再 `Assembly.Load` 试读，全部通过才覆盖正式文件。直接写目标路径一旦失败，游戏就加载到一个空壳 dll。

### 4. XML 只能在游戏进程退出后改

游戏退出时会把内存状态写回，运行期间改的内容会被覆盖。

---

## 四、"菜单改了又回滚"的排查顺序

遇到某个值改完又恢复，按这个顺序查载体，不要瞎改：

| 顺序 | 载体 | 怎么验证 |
|---|---|---|
| 1 | 每实体记录（本次 `Vehicles.xml`） | 改完立刻看文件里对应节点有没有变 |
| 2 | ini / 设置文件 | 改完重启，看菜单显示值 |
| 3 | 代码里的构造默认值 | 只在前两者都无效时才是它 |

**还要实测"哪一层真正参与渲染"。** 本次 `[Visuals] FlameStyle` 能从 ini 读到，但完全不参与渲染——火焰外观只取每车记录。ini 里那一行写了也没用。

推论：如果一个值是"用户可以在菜单里改、但下次生成又回到默认"，说明默认值在构造阶段就定死了，菜单改的只是当次实例。此时把默认值写死（本次 `SelectedFlameColor = 0`，Original 青色）就成了一种取舍：牺牲"每次都能自由选色"，换"刷出来永远是对的"。

---

## 五、出问题怎么判断是不是这次改的

**不要凭"最近动过什么"猜。** 本次用户怀疑氮气补丁触发了游戏启动报 `1359`，实际是四天前的旧记录。

三步定位：

1. **看文件修改时间**。`VERSION.log` 里确实有 `Error 1359`，但文件 mtime 是 12/11 20:11，而当天启动日志是 12/15 23:09——旧错误还在文件里，文件却根本没被今天写。
2. **看三份日志各管什么**：
   - `ScriptHookV.log`：asi 注册、游戏版本、纹理创建
   - `ScriptHookVDotNet.log`：托管脚本逐个加载、哪一行 Abort
   - mod 自己的 `.log`：功能层行为
3. **对比改动时间戳**。根目录三个 `.asi` 分别是 7/15、11/17、5/9，全早于本次改动；`ScriptHookV.dll` 也没换过。

### 关键区分：托管脚本和 asi 是两条路

| | 放哪 | 谁加载 | 失败表现 |
|---|---|---|---|
| 托管脚本（`.dll`） | `scripts\` | SHVDN | `ScriptHookVDotNet.log` 里 `Abort` / `Exception` |
| ASI 插件（`.asi`） | 游戏根目录 | ASI Loader（`dinput8.dll`） | ASI Loader 报 `unable to load` + `Error 1359` |

所以**改 `scripts\` 下的脚本 dll，不可能引发 asi 类的错误码**。把这两条路分清，能直接排除一大半误判。

---

## 六、备份链按"阶段 + 意图"命名

本次留了：`bak_orig`（原始）、`bak_ilpatch`（补丁前基线）、`bak_broken_getitem`（泛型索引器踩坑版）、`bak_before_nocolor`（颜色未写死版），ini 与 xml 同理（`bak_price0`、`bak_hud`、`bak_unify`、`bak_color0`）。

命名带意图的好处是回退时知道自己在退回哪个状态，而不是面对一堆 `bak1`、`bak2` 猜。
