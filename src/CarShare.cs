using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;

// ============================================================
//  共享车库 CarShare —— 三人共用，随时存车、随时叫车、随时还车
//  键盘 F6 / 手柄 RB + A：菜单（存车 / 叫车 / 归还 / 删除）
//  档名可在 scripts\CarShare\settings.txt 里改（pad / padmod / padkey）
// ============================================================
public class CarShare : Script
{
    private const int ModCount = 50;

    // 空描述统一用空格：这个版本的 LemonUI 在描述为空串时会把上一条留在框里，
    // 传一个空格才是真的把它清掉
    private const string D0 = " ";

    private class CarRec
    {
        public int Model;
        public string Plate = "";
        public int PlateStyle;

        public int PrimColor, SecColor, RimColor, PearlColor, TrimColor, DashColor;
        public bool Cust1, Cust2;
        public int R1, G1, B1, R2, G2, B2;

        public int WheelType, Tint, Livery;
        public int SR, SG, SB;
        public bool NeonOn;
        public int NR, NG, NB;
        public int Toggles;
        public int ExtraOff;

        public int[] ModIdx = new int[ModCount];
        public int[] ModVar = new int[ModCount];

        public int Dirt = -1;
        public float BodyHealth = -1f;

        public string Owner = "";
        public string DispName = "";
        public string Time = "";
        public int Cls = -1;
        public int Fav = 0;      // 1 = 收藏置顶
        public long Lu = 0;      // 最近使用时间（unix 秒）：叫车 / 存车时刷新，越大越靠前；0 = 从没用过

        public CarRec()
        {
            for (int i = 0; i < ModCount; i++) { ModIdx[i] = -1; ModVar[i] = 0; }
        }

        public int Mods
        {
            get
            {
                int n = 0;
                for (int i = 0; i < ModCount; i++) if (ModIdx[i] >= 0) n++;
                return n;
            }
        }
    }

    private readonly List<CarRec> cars = new List<CarRec>();
    private readonly List<int> spawned = new List<int>();
    private readonly Dictionary<string, int> active = new Dictionary<string, int>();
    private readonly Dictionary<int, BlipRec> blips = new Dictionary<int, BlipRec>();
    private int lastBlipSync = 0;
    private readonly System.Diagnostics.Stopwatch sw = new System.Diagnostics.Stopwatch();
    private readonly List<PaintJob> pendingPaint = new List<PaintJob>();
    private readonly List<PaintJob> pendingApply = new List<PaintJob>();
    private string dataDir = "";
    private string dataFile = "";
    private ObjectPool pool;
    private NativeMenu mainMenu;
    private NativeMenu spawnMenu;        // F7 独立的刷车器页面，跟车库菜单完全分开
    private ObjectPool spawnPool;
    private bool spawnWanted = false;
    private bool spawnConfirm = false;        // 刷车器：正在确认页（先看车，再决定买不买）
    private CatCar spawnPick = null;
    private string clipPeek = "";             // 打开刷车器时探到的剪贴板内容（给「从剪贴板刷车」那行做副标题）
    private bool clipPickMode = false;        // 剪贴板里一次有好几台时，正在选一台
    private List<string> clipModels = new List<string>();
    private List<CatCar> clipCandidates = new List<CatCar>();
    private readonly List<string> spawnRecent = new List<string>();   // 本次游戏里刷过的车（倒序，最多 8 台）
    private bool pendingRebuild = false;
    private CarRec pendingDestroy = null;
    private int dangerUnlockAt = 0;  // 已废弃：进危险操作页不再有冷却，留着只为兼容旧代码
    private Vehicle previewVeh = null;
    private CarRec previewRec = null;
    private bool previewOn = true;
    private int view = 0;          // 0=主菜单 1=摩托 2=飞行器 3=船艇 4=品牌一览 5=某品牌的车 6=危险操作 7=当前车辆 8=收藏 9=展示 10=展示·部件 11=展示·单项 12=外观改装 13=某改装槽 14=飞机外观 15=色系 16=色板 18=防护档（刷车器改用 F7 独立页，不再占 view）
    private string brandFilter = "";  // view=5 时正在看的品牌
    private int navLockUntil = 0;  // 刚打开/切换视图时短暂锁住方向输入，避免开菜单就跳到最底下
    private bool menuWasVisible = false;             // 上一帧菜单是否开着（给 B / 右键返回用）
    private bool menuWanted = false;                 // 我们本意是不是要让菜单开着（区分"游戏偷偷关了"）
    // 展示页的开关状态只记在菜单里，不去读 native（Enhanced 上读引擎/车灯/敞篷状态会崩）
    private int showTarget = 0;      // 展示页的单项页：1=引擎 2=车灯 3=敞篷
    private int modSlot = 0;         // 改装页正在看的槽（VehicleModType 的整数值）
    private int slotBackView = 12;   // 改装档位页返回到哪一页（12=改装列表，14=飞机外观）
    private int colorTarget = 1;     // 1=主色 2=副色 3=珠光
    private int colorGroup = 0;      // 正在看的色系
    private bool deleteConfirm = false;   // 删除要不要二次确认（settings.txt: deleteconfirm=0/1）

    // ---------------- 收费（游戏内现金） ----------------
    private int feeCall = 2000;      // 叫车
    private int feeRepair = 3000;    // 修复
    private int feeMod = 1500;       // 每改一个外观件
    private int feeMaxPerf = 30000;  // 一键满改
    private int feeSpawn = 5000;     // 从剪贴板刷车
    private int feePaint = 1000;     // 飞机涂装 / 颜色

    // ---------------- 刷车器目录（读 AutoCatalog 的 site_catalog.json） ----------------
    private class CatCar
    {
        public string Model = "";
        public string Label = "";
        public string Cat = "";
        public string CatCn = "";
        public int Price;
    }
    private readonly List<CatCar> catalog = new List<CatCar>();
    private int holdIdx = -1;        // 重建菜单后光标要停在的行；-1 = 第 0 行
    private int slotRow = 0;         // 改装槽列表里，当前这一槽在第几行

    // 同一时间只允许一台 CarShare 的车在路上（汽车 / 飞机 / 船 / 摩托都算），
    // 防止叫出一堆车把数据和地图图标搞乱；再叫就先把上一台收回
    private int deployedHandle = 0;
    // 对应那台车的对象引用：不在车上时，展示 / 改装 / 回收 都要靠它操作
    private Vehicle deployedVeh = null;

    // ---------------- 手柄触发 ----------------
    // 十字键在原版全被占用（上=电话、下=角色轮盘、左右=电台），拿它当开关会连菜单导航一起顶掉；
    // Y 会触发原版"下车"，所以用肩键 + A 当开关，按住肩键期间压掉原版电话/角色轮盘/电台，松开即恢复。
    // 默认触发键：RB + A（右手肩键，跟 LB 换了个边）
    private bool padOn = true;
    private int padModMask = 0x0200;   // RB
    private int padKeyMask = 0x1000;   // A
    private int prevPadBtn = 0;
    private bool padApiDead = false;
    private bool padLogged = false;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct XPadState
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [System.Runtime.InteropServices.DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern int XInputGetState(uint index, out XPadState state);

    public CarShare()
    {
        try
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string scriptsDir = Path.Combine(baseDir, "scripts");
            if (!Directory.Exists(scriptsDir)) scriptsDir = Path.Combine(Directory.GetCurrentDirectory(), "scripts");
            dataDir = Path.Combine(scriptsDir, "CarShare");
            dataFile = Path.Combine(dataDir, "garage.txt");
            Directory.CreateDirectory(dataDir);
            LoadCars();
            LoadSettings();
            LoadRealNames();
            LoadCatalog();
        }
        catch (Exception ex) { Log("init: " + ex); }

        pool = new ObjectPool();
        BuildMenus();
        spawnPool = new ObjectPool();
        BuildSpawnMenu();

        KeyDown += OnKeyDown;
        Tick += OnTick;
        Interval = 0;
        Log("CarShare 已加载，车辆数=" + cars.Count);
    }

    // ---------------- 设置 ----------------
    // 真名对照：由 AutoCatalog 的 site_catalog.json 生成，格式 哈希<TAB>真名
    private static readonly Dictionary<int, string> realNames = new Dictionary<int, string>();
    private static readonly Dictionary<int, string> makeNames = new Dictionary<int, string>();
    private static bool realNameOn = true;

    private void LoadRealNames()
    {
        try
        {
            string f = Path.Combine(dataDir, "realnames.txt");
            if (!File.Exists(f)) { Log("realnames.txt 不存在，菜单用游戏中文名"); return; }
            int n = 0;
            foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string[] p = line.Split('\t');
                if (p.Length < 2) continue;
                int h;
                string k = p[0].Trim();
                bool ok = k.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? int.TryParse(k.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h)
                    : int.TryParse(k, out h);
                if (!ok) continue;
                string v = p[1].Trim();
                if (v.Length == 0) continue;
                realNames[h] = v;
                n++;
            }
            Log("真名对照已载入 " + n + " 条");
        }
        catch (Exception ex) { Log("realnames: " + ex.Message); }
    }
    private void LoadSettings()
    {
        try
        {
            string f = Path.Combine(dataDir, "settings.txt");
            if (!File.Exists(f)) return;
            foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
            {
                string t = line.Trim();
                if (t.StartsWith("preview=")) previewOn = (t.Substring(8).Trim() != "0");
                else if (t.StartsWith("pad=")) padOn = ParseBool(t.Substring(4));
                else if (t.StartsWith("padmod=")) padModMask = ModMask(t.Substring(7).Trim());
                else if (t.StartsWith("padkey=")) padKeyMask = KeyMask(t.Substring(7).Trim());
                else if (t.StartsWith("realname=")) realNameOn = ParseBool(t.Substring(9));
                else if (t.StartsWith("deleteconfirm=")) deleteConfirm = ParseBool(t.Substring(14));
                else if (t.StartsWith("feecall=")) feeCall = ToInt(t.Substring(8).Trim(), feeCall);
                else if (t.StartsWith("feerepair=")) feeRepair = ToInt(t.Substring(10).Trim(), feeRepair);
                else if (t.StartsWith("feemod=")) feeMod = ToInt(t.Substring(7).Trim(), feeMod);
                else if (t.StartsWith("feemaxperf=")) feeMaxPerf = ToInt(t.Substring(11).Trim(), feeMaxPerf);
                else if (t.StartsWith("feespawn=")) feeSpawn = ToInt(t.Substring(9).Trim(), feeSpawn);
                else if (t.StartsWith("feepaint=")) feePaint = ToInt(t.Substring(9).Trim(), feePaint);
            }
        }
        catch { }
    }

    private static bool ParseBool(string v)
    {
        v = v.Trim();
        return v == "1" || v.Equals("on", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    // LB / RB / LS / RS / BACK / START / NONE
    private static int ModMask(string v)
    {
        switch (v.ToUpperInvariant())
        {
            case "LB": return 0x0100;
            case "RB": return 0x0200;
            case "LS": return 0x0040;
            case "RS": return 0x0080;
            case "BACK": return 0x0020;
            case "START": return 0x0010;
            case "NONE": return 0;
            default: return 0x0200;
        }
    }

    private static string ModName(int m)
    {
        if (m == 0x0100) return "LB";
        if (m == 0x0200) return "RB";
        if (m == 0x0040) return "LS";
        if (m == 0x0080) return "RS";
        if (m == 0x0020) return "BACK";
        if (m == 0x0010) return "START";
        if (m == 0) return "NONE";
        return "RB";
    }

    private static string KeyName(int m)
    {
        if (m == 0x0001) return "UP";
        if (m == 0x0002) return "DOWN";
        if (m == 0x0004) return "LEFT";
        if (m == 0x0008) return "RIGHT";
        if (m == 0x1000) return "A";
        if (m == 0x2000) return "B";
        if (m == 0x4000) return "X";
        if (m == 0x8000) return "Y";
        return "A";
    }

    // UP / DOWN / LEFT / RIGHT / A / B / X / Y
    private static int KeyMask(string v)
    {
        switch (v.ToUpperInvariant())
        {
            case "UP": return 0x0001;
            case "DOWN": return 0x0002;
            case "LEFT": return 0x0004;
            case "RIGHT": return 0x0008;
            case "A": return 0x1000;
            case "B": return 0x2000;
            case "X": return 0x4000;
            case "Y": return 0x8000;
            default: return 0x1000;
        }
    }

    private void SaveSettings()
    {
        try
        {
            File.WriteAllText(Path.Combine(dataDir, "settings.txt"),
                "preview=" + (previewOn ? "1" : "0") + "\r\n"
                + "pad=" + (padOn ? "1" : "0") + "\r\n"
                + "padmod=" + ModName(padModMask) + "\r\n"
                + "padkey=" + KeyName(padKeyMask) + "\r\n"
                + "realname=" + (realNameOn ? "1" : "0") + "\r\n"
                + "deleteconfirm=" + (deleteConfirm ? "1" : "0") + "\r\n"
                + "feecall=" + feeCall + "\r\n"
                + "feerepair=" + feeRepair + "\r\n"
                + "feemod=" + feeMod + "\r\n"
                + "feemaxperf=" + feeMaxPerf + "\r\n"
                + "feespawn=" + feeSpawn + "\r\n"
                + "feepaint=" + feePaint + "\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    private void Log(string s)
    {
        try
        {
            string f = Path.Combine(dataDir, "CarShare.log");
            // 不堆积：超过 512KB 就把旧日志挪成 CarShare.old.log（只留一份），主日志重新开始
            try
            {
                FileInfo fi = new FileInfo(f);
                if (fi.Exists && fi.Length > 512 * 1024)
                {
                    string old = Path.Combine(dataDir, "CarShare.old.log");
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(f, old);
                }
            }
            catch { }
            File.AppendAllText(f,
                DateTime.Now.ToString("HH:mm:ss") + "  " + s + "\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    // ---------------- 基础信息 ----------------
    private static string OwnerName()
    {
        try
        {
            Ped p = Game.Player.Character;
            uint h = (uint)p.Model.Hash;
            if (h == 225514697u) return "麦克";
            if (h == 2602752943u) return "富兰克林";
            if (h == 2608926626u) return "崔佛";
            return "未知";
        }
        catch { return "未知"; }
    }

    private static string ShortOwner(string owner)
    {
        if (owner == "麦克" || owner == "麦" || owner == "M") return "M";
        if (owner == "富兰克林" || owner == "富" || owner == "F") return "F";
        if (owner == "崔佛" || owner == "崔" || owner == "T") return "T";
        return "";
    }

    // 车库列表统一配色：全部蓝色（车型已通用，不再按角色分色）
    private static readonly Color RowBlue = Color.FromArgb(255, 90, 165, 255);      // 常态：亮蓝
    private static readonly Color RowBlueHover = Color.FromArgb(255, 20, 85, 175);  // 光标所在行（白底）：深蓝
    private static readonly Color FavGold = Color.FromArgb(255, 176, 118, 0);      // 收藏品牌（白底）：深金

    private static Color OwnerColor(string owner)
    {
        string t = ShortOwner(owner);
        if (t == "M") return Color.FromArgb(120, 175, 255);   // 麦克：蓝
        if (t == "F") return Color.FromArgb(140, 225, 150);   // 富兰克林：绿
        if (t == "T") return Color.FromArgb(255, 175, 110);   // 崔佛：橙
        return Color.FromArgb(230, 230, 230);
    }

    private static BlipColor OwnerBlipColor(string owner)
    {
        string t = ShortOwner(owner);
        if (t == "M") return BlipColor.Michael;
        if (t == "F") return BlipColor.Franklin;
        if (t == "T") return BlipColor.Trevor;
        return BlipColor.White;
    }

    private static string NameOfModel(int model)
    {
        try
        {
            string label = Function.Call<string>(Hash.GET_DISPLAY_NAME_FROM_VEHICLE_MODEL, model);
            if (string.IsNullOrEmpty(label)) return "";
            string zh = Game.GetLocalizedString(label);
            if (!string.IsNullOrEmpty(zh) && !zh.StartsWith("~") && zh != "NULL") return CleanName(zh);
            return CleanName(label);
        }
        catch { return ""; }
    }

    private static string MakeName(int model)
    {
        string hit;
        if (makeNames.TryGetValue(model, out hit)) return hit;
        string res = "";
        try
        {
            string label = Function.Call<string>(Hash.GET_MAKE_NAME_FROM_VEHICLE_MODEL, model);
            if (!string.IsNullOrEmpty(label))
            {
                string zh = Game.GetLocalizedString(label);
                res = (!string.IsNullOrEmpty(zh) && !zh.StartsWith("~") && zh != "NULL") ? CleanName(zh) : CleanName(label);
            }
        }
        catch { }
        makeNames[model] = res;
        return res;
    }

    // 游戏中文名里用 µ 当分隔符（B-11µ突击部队 / 密探µS），菜单字体不一定有这个字形，
    // 统一换成空格，顺便压掉重复空格
    private static string CleanName(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        s = s.Replace('\u00B5', ' ');
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        return s.Trim();
    }

    // 目录里的模型名大多是普通名字，少数新 DLC 车是 0x 开头的哈希，要按数值用
    private static int ModelHash(string model)
    {
        if (!string.IsNullOrEmpty(model) && model.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && model.Length > 2)
        {
            uint h;
            if (uint.TryParse(model.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h))
                return unchecked((int)h);
        }
        return Function.Call<int>(Hash.GET_HASH_KEY, model);
    }

    // 刷车器里显示的车名：一律用游戏官方中文名（真实品牌只留在网页图鉴当原型备注）
    private static string CatName(CatCar c)
    {
        try
        {
            string n = NameOfModel(ModelHash(c.Model));
            if (!string.IsNullOrEmpty(n)) return n;
        }
        catch { }
        return c.Label;
    }

    // ---------------- 存档 ----------------
    private static int ToInt(string s, int def)
    {
        int v;
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
        return def;
    }

    private static long ToLong(string s, long def)
    {
        long v;
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
        return def;
    }

    private static int ToModel(string s)
    {
        long l;
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
            return unchecked((int)(uint)l);
        return 0;
    }

    private static float ToFloat(string s, float def)
    {
        float v;
        if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
        return def;
    }

    private static int[] ToInts(string s, int n)
    {
        int[] o = new int[n];
        string[] p = s.Split(',');
        for (int i = 0; i < n; i++) o[i] = (i < p.Length) ? ToInt(p[i], 0) : 0;
        return o;
    }

    private void LoadCars()
    {
        cars.Clear();
        if (!File.Exists(dataFile)) return;
        foreach (string raw in File.ReadAllLines(dataFile, Encoding.UTF8))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            CarRec r = ParseLine(line);
            if (r != null && r.Model != 0) cars.Add(r);
        }
    }

    private CarRec ParseLine(string line)
    {
        CarRec r = new CarRec();
        foreach (string part in line.Split(';'))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string k = part.Substring(0, eq);
            string v = part.Substring(eq + 1);
            switch (k)
            {
                case "v": r.Model = ToModel(v); break;
                case "p": r.Plate = v; break;
                case "pls": r.PlateStyle = ToInt(v, 0); break;
                case "pc": r.PrimColor = ToInt(v, 0); break;
                case "sc": r.SecColor = ToInt(v, 0); break;
                case "rc": r.RimColor = ToInt(v, 0); break;
                case "pe": r.PearlColor = ToInt(v, 0); break;
                case "tc": r.TrimColor = ToInt(v, 0); break;
                case "dc": r.DashColor = ToInt(v, 0); break;
                case "cu1": r.Cust1 = ToInt(v, 0) == 1; break;
                case "cu2": r.Cust2 = ToInt(v, 0) == 1; break;
                case "rgb1": { int[] a = ToInts(v, 3); r.R1 = a[0]; r.G1 = a[1]; r.B1 = a[2]; break; }
                case "rgb2": { int[] a = ToInts(v, 3); r.R2 = a[0]; r.G2 = a[1]; r.B2 = a[2]; break; }
                case "wt": r.WheelType = ToInt(v, 0); break;
                case "ti": r.Tint = ToInt(v, 0); break;
                case "li": r.Livery = ToInt(v, -1); break;
                case "sm": { int[] a = ToInts(v, 3); r.SR = a[0]; r.SG = a[1]; r.SB = a[2]; break; }
                case "ne": { int[] a = ToInts(v, 4); r.NeonOn = a[0] == 1; r.NR = a[1]; r.NG = a[2]; r.NB = a[3]; break; }
                case "tg": r.Toggles = ToInt(v, 0); break;
                case "ex": r.ExtraOff = ToInt(v, 0); break;
                case "dr": r.Dirt = ToInt(v, -1); break;
                case "bh": r.BodyHealth = ToFloat(v, -1f); break;
                case "o": r.Owner = v; break;
                case "t": r.Time = v; break;
                case "cl": r.Cls = ToInt(v, -1); break;
                case "fv": r.Fav = ToInt(v, 0); break;
                case "lu": r.Lu = ToLong(v, 0); break;
            }
        }
        int modPos = line.IndexOf("mod=");
        if (modPos >= 0)
        {
            int end = line.IndexOf(';', modPos);
            string seg = end > 0 ? line.Substring(modPos + 4, end - modPos - 4) : line.Substring(modPos + 4);
            foreach (string it in seg.Split(','))
            {
                string[] f = it.Split(':');
                if (f.Length < 2) continue;
                int idx = ToInt(f[0], -1);
                if (idx < 0 || idx >= ModCount) continue;
                r.ModIdx[idx] = ToInt(f[1], -1);
                r.ModVar[idx] = (f.Length > 2) ? ToInt(f[2], 0) : 0;
            }
        }
        r.DispName = NameOfModel(r.Model);
        // 老记录里 cl=-1 的，用模型名补一次分类，否则飞行器/船会被当成汽车排进主列表
        if (r.Cls < 0)
        {
            try { r.Cls = Function.Call<int>(Hash.GET_VEHICLE_CLASS_FROM_NAME, r.Model); } catch { }
        }
        return r;
    }

    private static string Line(CarRec r)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("v=").Append(r.Model);
        sb.Append(";p=").Append(r.Plate);
        sb.Append(";pls=").Append(r.PlateStyle);
        sb.Append(";pc=").Append(r.PrimColor);
        sb.Append(";sc=").Append(r.SecColor);
        sb.Append(";rc=").Append(r.RimColor);
        sb.Append(";pe=").Append(r.PearlColor);
        sb.Append(";tc=").Append(r.TrimColor);
        sb.Append(";dc=").Append(r.DashColor);
        sb.Append(";cu1=").Append(r.Cust1 ? 1 : 0);
        sb.Append(";cu2=").Append(r.Cust2 ? 1 : 0);
        sb.Append(";rgb1=").Append(r.R1).Append(',').Append(r.G1).Append(',').Append(r.B1);
        sb.Append(";rgb2=").Append(r.R2).Append(',').Append(r.G2).Append(',').Append(r.B2);
        sb.Append(";wt=").Append(r.WheelType);
        sb.Append(";ti=").Append(r.Tint);
        sb.Append(";li=").Append(r.Livery);
        sb.Append(";sm=").Append(r.SR).Append(',').Append(r.SG).Append(',').Append(r.SB);
        sb.Append(";ne=").Append(r.NeonOn ? 1 : 0).Append(',').Append(r.NR).Append(',').Append(r.NG).Append(',').Append(r.NB);
        sb.Append(";tg=").Append(r.Toggles);
        sb.Append(";ex=").Append(r.ExtraOff);
        sb.Append(";dr=").Append(r.Dirt);
        sb.Append(";bh=").Append(r.BodyHealth.ToString("0.0", CultureInfo.InvariantCulture));
        sb.Append(";o=").Append(r.Owner);
        sb.Append(";t=").Append(r.Time);
        sb.Append(";cl=").Append(r.Cls);
        sb.Append(";fv=").Append(r.Fav);
        sb.Append(";lu=").Append(r.Lu);
        sb.Append(";mod=");
        bool first = true;
        for (int i = 0; i < ModCount; i++)
        {
            if (r.ModIdx[i] < 0) continue;
            if (!first) sb.Append(',');
            sb.Append(i).Append(':').Append(r.ModIdx[i]).Append(':').Append(r.ModVar[i]);
            first = false;
        }
        return sb.ToString();
    }

    private void SaveCars()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("# 共享车库 由 CarShare 生成，三个角色共用\r\n");
        foreach (CarRec r in cars) sb.Append(Line(r)).Append("\r\n");
        try { File.WriteAllText(dataFile, sb.ToString(), new UTF8Encoding(false)); }
        catch (Exception ex) { Log("save: " + ex.Message); }
    }

    // ---------------- 采集 ----------------
    private CarRec Capture(Vehicle v, bool quiet = false)
    {
        CarRec r = new CarRec();
        r.Model = v.Model.Hash;
        try { r.Cls = Function.Call<int>(Hash.GET_VEHICLE_CLASS, v.Handle); } catch { r.Cls = -1; }

        VehicleModCollection m = v.Mods;
        r.Plate = m.LicensePlate;
        r.PlateStyle = (int)m.LicensePlateStyle;
        r.WheelType = (int)m.WheelType;
        r.Tint = (int)m.WindowTint;
        r.Livery = m.Livery;

        r.PrimColor = (int)m.PrimaryColor;
        r.SecColor = (int)m.SecondaryColor;
        r.RimColor = (int)m.RimColor;
        r.PearlColor = (int)m.PearlescentColor;
        r.TrimColor = (int)m.TrimColor;
        r.DashColor = (int)m.DashboardColor;

        r.Cust1 = m.IsPrimaryColorCustom;
        if (r.Cust1)
        {
            Color c1 = m.CustomPrimaryColor;
            r.R1 = c1.R; r.G1 = c1.G; r.B1 = c1.B;
        }
        r.Cust2 = m.IsSecondaryColorCustom;
        if (r.Cust2)
        {
            Color c2 = m.CustomSecondaryColor;
            r.R2 = c2.R; r.G2 = c2.G; r.B2 = c2.B;
        }

        Color smoke = m.TireSmokeColor;
        r.SR = smoke.R; r.SG = smoke.G; r.SB = smoke.B;

        r.NeonOn = m.IsNeonLightsOn(VehicleNeonLight.Left);
        Color neon = m.NeonLightsColor;
        r.NR = neon.R; r.NG = neon.G; r.NB = neon.B;

        for (int i = 0; i < ModCount; i++)
        {
            VehicleModType t = (VehicleModType)i;
            if (i == 18)
            {
                // 涡轮走原生，SHVDN 的集合封面对这个槽位不可靠
                if (TurboIndex(v) >= 0) r.ModIdx[i] = 0;
                continue;
            }
            try
            {
                VehicleMod mod = m[t];
                int cnt = mod.Count;          // 该槽位可选项数量，0=这车没有这个槽
                if (cnt <= 0) continue;
                int ix = mod.Index;           // -1 = 没装
                if (ix < 0) continue;
                r.ModIdx[i] = ix;
                r.ModVar[i] = mod.Variation ? 1 : 0;
            }
            catch { }
        }

        foreach (VehicleToggleModType tt in Enum.GetValues(typeof(VehicleToggleModType)))
        {
            try { if (m[tt].IsInstalled) r.Toggles |= (1 << (int)tt); }
            catch { }
        }

        for (int i = 0; i < 14; i++)
        {
            if (!Function.Call<bool>(Hash.DOES_EXTRA_EXIST, v, i)) continue;
            if (!Function.Call<bool>(Hash.IS_VEHICLE_EXTRA_TURNED_ON, v, i)) r.ExtraOff |= (1 << i);
        }

        // 防护档不在车身上存着，只能从"这台实体设过什么"反查
        r.Dirt = (int)Math.Round(v.DirtLevel);
        r.BodyHealth = v.BodyHealth;
        r.Owner = OwnerName();
        r.DispName = NameOfModel(r.Model);
        r.Time = DateTime.Now.ToString("MM-dd HH:mm");
        if (!quiet) Log("capture colors pc=" + r.PrimColor + " sc=" + r.SecColor + " pe=" + r.PearlColor
            + " rc=" + r.RimColor + " cust1=" + r.Cust1 + " rgb1=" + r.R1 + "," + r.G1 + "," + r.B1
            + " cust2=" + r.Cust2 + " rgb2=" + r.R2 + "," + r.G2 + "," + r.B2 + " mods=" + ModDump(r));
        return r;
    }

    // ---------------- 存车 ----------------
    private void StoreCurrent()
    {
        Vehicle v = ActionTarget();
        if (v == null) { Notify("~y~现在没有可保存的车"); return; }
        StoreVehicle(v);
    }

    // 存 / 更新一台车（同型号同车牌则覆盖旧记录）
    private void StoreVehicle(Vehicle v)
    {
        try
        {
            if (v == null || !v.Exists()) return;

            // 这里不再自动满改性能件：满改只走「一键性能满改」手动项，
            // 也不要再调 InstallModKit —— 装套件会把车上现有的改装件重置成默认
            CarRec r = Capture(v);

            int found = -1;
            for (int i = 0; i < cars.Count; i++)
            {
                if (cars[i].Model == r.Model && cars[i].Plate == r.Plate && cars[i].Plate.Length > 0) { found = i; break; }
            }
            bool updated = found >= 0;
            if (updated)
            {
                string oldOwner = cars[found].Owner;   // 归属跟车不跟人：谁改都还是原车主的车
                cars.RemoveAt(found);
                if (!string.IsNullOrEmpty(oldOwner)) r.Owner = oldOwner;
            }
            r.Lu = DateTimeOffset.Now.ToUnixTimeSeconds();   // 刚开过 / 刚存过 = 刚用过
            cars.Add(r);
            SaveCars();
            pendingRebuild = true;

            Notify((updated ? "~g~已更新：" : "~g~已入库：") + NameOf(r) + "  " + r.Plate);
            // 改装清单 / 颜色这些细节只写日志，界面上不再堆
            Log("store " + NameOf(r) + " " + r.Plate + " mods=" + r.Mods + " [" + ModDump(r) + "]"
                + " pc=" + r.PrimColor + " sc=" + r.SecColor + " wt=" + r.WheelType
                + " toggles=" + r.Toggles + " by " + r.Owner + " updated=" + updated);
        }
        catch (Exception ex)
        {
            Notify("~r~存车失败：" + ex.Message);
            Log("store error: " + ex);
        }
    }

    // 一个动作完成换车：先把现在开的车存/更新，再刷出目标车
    private void SwitchTo(CarRec target)
    {
        try
        {
            Ped p = Game.Player.Character;
            Vehicle cur = (p != null && p.IsInVehicle()) ? p.CurrentVehicle : null;

            bool self = false;
            if (cur != null && cur.Exists())
            {
                string plate = "";
                try { plate = cur.Mods.LicensePlate; } catch { }
                self = plate.Length > 0 && cur.Model.Hash == target.Model && plate == target.Plate;
                StoreVehicle(cur);   // 存下（或更新）现在这台；已在库就是刷新改装和颜色
            }

            if (self)
            {
                Notify("~g~本车记录已刷新，不用换车");
                return;
            }

            // 换车等于"先把现在这台收掉再叫新的"，这样路上始终只有一台。
            // 人先被挪到车边，再把车删掉，否则会被一起带走
            if (cur != null && cur.Exists() && (spawned.Contains(cur.Handle) || cur.Handle == DeployedHandle()))
            {
                int oldH = cur.Handle;
                int oldModel = cur.Model.Hash;
                string oldPlate = "";
                try { oldPlate = cur.Mods.LicensePlate; } catch { }
                try { p.Position = cur.Position + cur.RightVector * -2.2f; } catch { }
                RemoveBlip(oldH);
                try
                {
                    Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, oldH, true, true);
                    cur.Delete();
                }
                catch (Exception ex) { Log("switch delete: " + ex.Message); }
                spawned.Remove(oldH);
                if (oldPlate.Length > 0) active.Remove(KeyOf(oldModel, oldPlate));
                if (deployedHandle == oldH) { deployedHandle = 0; deployedVeh = null; }
                Log("switch: 已收掉当前车 handle=" + oldH);
            }

            CallCar(target);
        }
        catch (Exception ex)
        {
            Notify("~r~换车失败：" + ex.Message);
            Log("switch error: " + ex);
        }
    }

    private static string ModDump(CarRec r)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < ModCount; i++)
        {
            if (r.ModIdx[i] < 0) continue;
            if (sb.Length > 0) sb.Append(',');
            sb.Append(i).Append(':').Append(r.ModIdx[i]);
        }
        return sb.Length > 0 ? sb.ToString() : "none";
    }

    private static string NameOf(CarRec r)
    {
        string rn;
        if (realNameOn && realNames.TryGetValue(r.Model, out rn) && !string.IsNullOrEmpty(rn)) return rn;
        return string.IsNullOrEmpty(r.DispName) ? ("车型 " + r.Model) : r.DispName;
    }

    // ---------------- 品牌归类 ----------------
    // 品牌名本身就是车名的第一个词，有的是两个词，单独列出来
    private static readonly string[] MultiBrands = {
        "Alfa Romeo", "Aston Martin", "Land Rover", "Range Rover",
        "De Tomaso", "Mercedes-Benz", "Mercedes-AMG", "Rolls-Royce", "Austin-Healey"
    };

    private static string BrandOf(CarRec r)
    {
        // 车名统一成游戏官方中文名后，中文名里没有“品牌 + 车型”的空格，不能再拿
        // 车名第一个词当品牌；直接用游戏给的车厂名（佩嘉西 / 古罗帝 / 绝致…）
        string mk = MakeName(r.Model);
        if (!string.IsNullOrEmpty(mk))
        {
            foreach (string mb in MultiBrands)
                if (mk.StartsWith(mb, StringComparison.OrdinalIgnoreCase))
                    return CanonBrand(mb);
            int sp = mk.IndexOf(' ');
            return CanonBrand(sp > 0 ? mk.Substring(0, sp) : mk);
        }
        return "其他";
    }

    // 同一厂商的不同写法并到一个页里，免得分成两页
    private static string CanonBrand(string b)
    {
        if (b.Equals("Range Rover", StringComparison.OrdinalIgnoreCase)) return "Land Rover";
        if (b.Equals("Mercedes-AMG", StringComparison.OrdinalIgnoreCase)) return "Mercedes-Benz";
        return b;
    }

    // 车库里出现过的品牌，按字母序
    private List<string> BrandList()
    {
        List<string> list = new List<string>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CarRec r in cars)
        {
            string b = BrandOf(r);
            if (string.IsNullOrEmpty(b)) continue;
            if (seen.Add(b)) list.Add(b);
        }
        // 品牌名现在是中文（佩嘉西 / 古罗帝），按拼音排，别按 Unicode 码点乱序
        try { list.Sort(StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), false)); }
        catch { list.Sort(StringComparer.OrdinalIgnoreCase); }
        return list;
    }

    // ---------------- 叫车 ----------------
    // 从近到远一圈圈找水面，返回最近的水面坐标
    private static bool FindWater(Vector3 from, out Vector3 pos)
    {
        pos = Vector3.Zero;
        float best = float.MaxValue;
        Vector3 bestPos = Vector3.Zero;

        for (float radius = 10f; radius <= 400f; radius += 10f)
        {
            for (int a = 0; a < 16; a++)
            {
                float ang = a * (float)(Math.PI * 2.0 / 16.0);
                float x = from.X + (float)Math.Cos(ang) * radius;
                float y = from.Y + (float)Math.Sin(ang) * radius;

                OutputArgument wh = new OutputArgument();
                bool ok = false;
                try { ok = Function.Call<bool>(Hash.GET_WATER_HEIGHT, x, y, from.Z + 1f, wh); }
                catch { ok = false; }
                if (!ok) continue;

                float h = wh.GetResult<float>();
                if (h < -100f) continue;                 // 无效水面
                if (h > from.Z + 60f) continue;          // 离谱高度

                Vector3 cand = new Vector3(x, y, h);
                float d = cand.DistanceTo(from);
                if (d < best) { best = d; bestPos = cand; }
            }
            if (best < float.MaxValue) break;            // 这一圈找到了就收工
        }

        if (best >= float.MaxValue) return false;
        pos = bestPos;
        return true;
    }
    // ---------------- 找可通行路面 ----------------
    private static bool FindRoadSpot(Vector3 from, float maxDist, out Vector3 pos, out float heading, out float dist)
    {
        pos = from; heading = 0f; dist = 0f;
        try
        {
            OutputArgument pa = new OutputArgument();
            OutputArgument ha = new OutputArgument();
            bool ok = Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING,
                from.X, from.Y, from.Z, pa, ha, 1, maxDist, 0f);
            if (!ok) return false;
            Vector3 p = pa.GetResult<Vector3>();
            float h = ha.GetResult<float>();
            if (p.X == 0f && p.Y == 0f) return false;
            if (Math.Abs(p.Z - from.Z) > 25f) return false;
            pos = p; heading = h; dist = p.DistanceTo(from);
            return true;
        }
        catch { return false; }
    }

    // ---------------- 车辆预览（悬停即显示实体车） ----------------
    private void ShowPreview(CarRec r, bool force = false)
    {
        try
        {
            if ((!previewOn && !force) || r == null) { HidePreview(); return; }
            if (previewVeh != null && previewVeh.Exists() && previewRec == r) return;

            HidePreview();
            if (!Function.Call<bool>(Hash.IS_MODEL_VALID, r.Model)) return;

            Ped p = Game.Player.Character;
            if (p == null) return;

            float dist = (r.Cls == 15 || r.Cls == 16) ? 14f : 6.5f;
            Vector3 pos = p.Position + p.ForwardVector * dist + p.RightVector * 3.0f;
            if (r.Cls == 15 || r.Cls == 16) pos += new Vector3(0, 0, 3f);

            Function.Call(Hash.REQUEST_MODEL, r.Model);
            Vehicle v = World.CreateVehicle(new Model(r.Model), pos, p.Heading + 180f);
            if (v == null || !v.Exists()) return;

            ReapplyAll(v, r);

            Function.Call(Hash.SET_ENTITY_COLLISION, v, false, false);
            Function.Call(Hash.FREEZE_ENTITY_POSITION, v, true);
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v, true, true);
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, v, true);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, v, 2);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, v, false, false, false);

            previewVeh = v;
            previewRec = r;
        }
        catch (Exception ex) { Log("preview: " + ex.Message); }
    }

    private void HidePreview()
    {
        try
        {
            if (previewVeh != null && previewVeh.Exists())
            {
                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, previewVeh, true, true);
                previewVeh.Delete();
            }
        }
        catch { }
        previewVeh = null;
        previewRec = null;
    }

    private void OnMenuSelection(object sender, SelectedEventArgs e)
    {
        try
        {
                if (!previewOn) { HidePreview(); return; }
            if (mainMenu == null) return;
            NativeMenu mn = sender as NativeMenu;
            if (mn == null) return;
            NativeItem sel = mn.SelectedItem;
            CarRec r = (sel != null) ? (sel.Tag as CarRec) : null;
            if (r != null) ShowPreview(r);
            else HidePreview();
        }
        catch (Exception ex) { Log("selection: " + ex.Message); }
    }

    // ---------------- 收费 ----------------
    private static string Cash(int n) { return "$" + n.ToString("N0", CultureInfo.InvariantCulture); }

    private int MyMoney()
    {
        try { return Game.Player.Money; }
        catch { return -1; }
    }

    // 开工前先查钱：不够就直接退出，别先干活再报错
    private bool CanPay(int amount, string what)
    {
        if (amount <= 0) return true;
        int have = MyMoney();
        if (have < 0) return true;            // 读不到现金（异常/线上）就不拦，功能优先
        if (have < amount)
        {
            Notify("~r~钱不够：" + what + " 要 " + Cash(amount) + "，你现在 " + Cash(have));
            Log("pay refused " + what + " need=" + amount + " have=" + have);
            return false;
        }
        return true;
    }

    // 事成之后再扣，失败不扣钱
    private void Pay(int amount, string what)
    {
        if (amount <= 0) return;
        try
        {
            int have = Game.Player.Money;
            if (have < amount) { Log("pay skip " + what + " have=" + have + " need=" + amount); return; }
            Game.Player.Money = have - amount;
            Notify("~b~-" + Cash(amount) + "　" + what + "（余 " + Cash(have - amount) + "）");
            Log("pay " + amount + " for " + what + " left=" + (have - amount));
        }
        catch (Exception ex) { Log("pay error: " + ex.Message); }
    }

    // ---------------- 修复 ----------------
    private void RepairCurrent()
    {
        try
        {
            Vehicle v = ActionTarget();
            if (v == null) { Notify("~y~没有可修的车"); return; }
            if (!CanPay(feeRepair, "修复")) return;

            Function.Call(Hash.SET_VEHICLE_FIXED, v);
            Function.Call(Hash.SET_VEHICLE_BODY_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_ENGINE_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_PETROL_TANK_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, v, 0.0f);
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, v, false);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, v, true, true, false);

            Notify("~g~已修好");
            Pay(feeRepair, "修复");
            Log("repair ok");
        }
        catch (Exception ex)
        {
            Notify("~r~修复失败：" + ex.Message);
            Log("repair error: " + ex);
        }
    }

    // ---------------- 彻底销毁 ----------------
    // 记录 + 世界实体 + 地图图标，一起清掉
    private void DestroyCar(CarRec r)
    {
        try
        {
            if (r == null) return;
            string name = NameOf(r) + " " + r.Plate;

            // 1) 清图标 + 删实体
            int h;
            if (active.TryGetValue(KeyOf(r.Model, r.Plate), out h))
            {
                RemoveBlip(h);
                try
                {
                    if (Function.Call<bool>(Hash.DOES_ENTITY_EXIST, h))
                    {
                        Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, h, true, true);
                        Entity e = Entity.FromHandle(h);
                        if (e != null && e.Exists()) e.Delete();
                    }
                }
                catch { }
                active.Remove(KeyOf(r.Model, r.Plate));
                spawned.Remove(h);
                if (deployedHandle == h) { deployedHandle = 0; deployedVeh = null; }
            }

            // 2) 清记录
            cars.Remove(r);
            SaveCars();
            pendingRebuild = true;

            Notify("~r~已销毁：" + name + "（记录和车都没了）");
            Log("destroy " + name);
        }
        catch (Exception ex)
        {
            Notify("~r~销毁失败：" + ex.Message);
            Log("destroy error: " + ex);
        }
    }

    // ---------------- 地图图标 ----------------
    private static BlipSprite SpriteFor(int cls)
    {
        if (cls == 8 || cls == 13) return BlipSprite.PersonalVehicleBike;   // 摩托 / 自行车
        if (cls == 14) return BlipSprite.Boat;
        if (cls == 15) return BlipSprite.Helicopter;
        if (cls == 16) return BlipSprite.Plane;
        return BlipSprite.PersonalVehicleCar;
    }

    private class BlipRec
    {
        public Blip B;
        public int Model;
        public string Plate = "";
        public string Label = "";
    }

    private void AddBlip(Vehicle v, CarRec r)
    {
        try
        {
            if (v == null || !v.Exists()) return;
            RemoveBlip(v.Handle);

            Blip b = World.CreateBlip(v.Position);
            if (b == null) return;

            int id = Ordered().IndexOf(r) + 1;
            string label = (id > 0 ? id.ToString("00") + " " : "") + NameOf(r) + "  " + ShortOwner(r.Owner);

            b.Sprite = SpriteFor(r.Cls);
            b.Color = OwnerBlipColor(r.Owner);
            b.Name = label;
            b.IsShortRange = false;                      // 全图都能看见
            b.DisplayType = BlipDisplayType.BothMapSelectable;
            b.Scale = 0.85f;

            blips[v.Handle] = new BlipRec { B = b, Model = r.Model, Plate = r.Plate, Label = label };
            Log("blip add " + NameOf(r) + " " + r.Plate + " handle=" + v.Handle);
        }
        catch (Exception ex) { Log("blip add error: " + ex.Message); }
    }

    // 还车 / 回收 / 删记录统一走这里，保证图标一定消失
    private void RemoveBlip(int handle)
    {
        BlipRec rec;
        if (!blips.TryGetValue(handle, out rec)) return;
        try { if (rec.B != null && rec.B.Exists()) rec.B.Delete(); } catch { }
        blips.Remove(handle);
        Log("blip remove handle=" + handle);
    }

    // 兜底校验：图标对应的实体必须还是同一台车（型号对得上），否则一律删掉
    private void SyncBlips()
    {
        try
        {
            List<int> dead = new List<int>();
            foreach (KeyValuePair<int, BlipRec> kv in blips)
            {
                bool alive = false;
                try { alive = Function.Call<bool>(Hash.DOES_ENTITY_EXIST, kv.Key); } catch { }
                if (!alive) { dead.Add(kv.Key); continue; }

                try
                {
                    int model = Function.Call<int>(Hash.GET_ENTITY_MODEL, kv.Key);
                    if (model != kv.Value.Model) { dead.Add(kv.Key); continue; }   // 句柄被回收给了别的车

                    Entity e = Entity.FromHandle(kv.Key);
                    if (e == null || !e.Exists()) { dead.Add(kv.Key); continue; }
                    kv.Value.B.Position = e.Position;
                }
                catch { dead.Add(kv.Key); }
            }
            foreach (int h in dead) RemoveBlip(h);
        }
        catch (Exception ex) { Log("blip sync: " + ex.Message); }
    }

    // 把散落在世界里的同款车（比如麦克正开着的那台）收回来，保证世界上只有一台
    private void ReclaimExisting(CarRec r)
    {
        try
        {
            string key = KeyOf(r.Model, r.Plate);
            int old;
            if (!active.TryGetValue(key, out old)) return;
            if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, old)) { active.Remove(key); return; }

            Ped me = Game.Player.Character;
            if (me != null && me.IsInVehicle() && me.CurrentVehicle.Handle == old) return;  // 自己就在车上，不动

            Entity e = Entity.FromHandle(old);
            if (e == null || !e.Exists()) { active.Remove(key); return; }

            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, old, true, true);
            e.Delete();
            RemoveBlip(old);
            active.Remove(key);
            spawned.Remove(old);
            if (deployedHandle == old) { deployedHandle = 0; deployedVeh = null; }
            Notify("~y~" + NameOf(r) + " " + r.Plate + " 之前在别处，已收回");
            Log("reclaim " + NameOf(r) + " " + r.Plate);
        }
        catch (Exception ex) { Log("reclaim error: " + ex.Message); }
    }

    // 现在"A 在路上"的那台 CarShare 车（0 = 没有）；实体已经没了就自动清空
    private int DeployedHandle()
    {
        if (deployedHandle == 0) return 0;
        bool ok = false;
        try
        {
            ok = Function.Call<bool>(Hash.DOES_ENTITY_EXIST, deployedHandle)
                 && Function.Call<bool>(Hash.IS_ENTITY_A_VEHICLE, deployedHandle);
        }
        catch { ok = false; }
        if (!ok) { deployedHandle = 0; deployedVeh = null; }
        return deployedHandle;
    }

    // 在路上那台车的对象（拿不到就 null）
    private Vehicle DeployedVehicle()
    {
        int h = DeployedHandle();
        if (h == 0) { deployedVeh = null; return null; }
        if (deployedVeh != null && deployedVeh.Exists() && deployedVeh.Handle == h) return deployedVeh;
        deployedVeh = null;   // 句柄还在但对象丢了（重载脚本之类），以后只按句柄处理
        return null;
    }

    // 菜单动作的作用对象：人在车上＝当前这台；不在车上＝在路上的那台 CarShare 车
    private Vehicle ActionTarget()
    {
        Ped p = Game.Player.Character;
        if (p != null && p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists())
            return p.CurrentVehicle;
        return DeployedVehicle();
    }

    // 收回上一台；自己在车上就不动它（返回 false，让调用方放弃这次叫车）
    private bool ReclaimDeployed(Ped p)
    {
        int h = DeployedHandle();
        if (h == 0) return true;

        if (p != null && p.IsInVehicle() && p.CurrentVehicle.Handle == h)
        {
            Notify("~y~先把现在这台回收，才能叫下一台");
            return false;
        }

        int model = 0;
        string plate = "";
        try
        {
            model = Function.Call<int>(Hash.GET_ENTITY_MODEL, h);
            plate = Function.Call<string>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT, h);
        }
        catch { }

        RemoveBlip(h);
        try
        {
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, h, true, true);
            Entity e = Entity.FromHandle(h);
            if (e != null && e.Exists()) e.Delete();
        }
        catch (Exception ex) { Log("reclaim deployed: " + ex.Message); }

        spawned.Remove(h);
        if (plate.Length > 0) active.Remove(KeyOf(model, plate));
        deployedHandle = 0;
        deployedVeh = null;
        Log("reclaim deployed handle=" + h + " model=" + model + " plate=" + plate);
        Notify("~y~上一台已收回");
        return true;
    }

    // ---------------- 刷车器 ----------------
    private static string CatCnOf(string c)
    {
        switch (c)
        {
            case "Sports": return "跑车";
            case "Muscle": return "肌肉车";
            case "Off-Road": return "越野车";
            case "Supers": return "超级跑车";
            case "Motorcycles": return "摩托车";
            case "Sports Classics": return "经典跑车";
            case "SUVs": return "SUV";
            case "Sedans": return "轿车";
            case "Planes": return "飞机";
            case "Vans": return "厢式车";
            case "Emergency": return "应急车辆";
            case "Helicopters": return "直升机";
            case "Boats": return "船艇";
            case "Utility": return "工具车";
            case "Commercial": return "商用车辆";
            case "Coupes": return "双门轿跑";
            case "Compacts": return "紧凑型";
            case "Military": return "军用车辆";
            case "Service": return "服务车辆";
            case "Industrial": return "工业车辆";
            case "Cycles": return "自行车";
            case "Open Wheel": return "方程式";
            default: return c;
        }
    }

    // 直接用 AutoCatalog 那份目录，网页和游戏里看到的是同一批车
    private void LoadCatalog()
    {
        catalog.Clear();
        try
        {
            string f = Path.Combine(Path.GetDirectoryName(dataDir), "AutoCatalog", "site_catalog.json");
            if (!File.Exists(f)) { Log("catalog missing: " + f); return; }
            string txt = File.ReadAllText(f, Encoding.UTF8);
            foreach (Match m in Regex.Matches(txt,
                "\"model\"\\s*:\\s*\"([^\"]+)\"[\\s\\S]{0,500}?\"label\"\\s*:\\s*\"([^\"]*)\"[\\s\\S]{0,200}?\"category\"\\s*:\\s*\"([^\"]*)\"[\\s\\S]{0,120}?\"price\"\\s*:\\s*(-?\\d+)"))
            {
                CatCar c = new CatCar();
                c.Model = m.Groups[1].Value;
                c.Label = m.Groups[2].Value.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();
                c.Cat = m.Groups[3].Value;
                c.CatCn = CatCnOf(c.Cat);
                c.Price = ToInt(m.Groups[4].Value, 0);
                if (c.Model.Length > 0) catalog.Add(c);
            }
            Log("catalog loaded: " + catalog.Count);
        }
        catch (Exception ex) { Log("catalog error: " + ex.Message); }
    }

    private void SpawnCatalog(CatCar c)
    {
        try
        {
            // 钱不够就留在确认页，别把车刷出来也别把页面关了
            if (!CanPay(feeSpawn, "刷车")) { if (spawnMenu != null) spawnMenu.Visible = true; return; }

            CarRec tmp = new CarRec();
            tmp.Model = ModelHash(c.Model);
            tmp.Plate = "";
            tmp.DispName = CatName(c);
            try { tmp.Cls = Function.Call<int>(Hash.GET_VEHICLE_CLASS_FROM_NAME, tmp.Model); }
            catch { tmp.Cls = 0; }

            HidePreview();                                      // 预览那台先撤掉，避免和真刷出来的重叠
            if (spawnMenu != null) spawnMenu.Visible = false;    // 刷完先把这一页收了，免得挡视线
            spawnWanted = false;
            spawnConfirm = false;
            spawnPick = null;
            clipPickMode = false;

            // 记进「再刷一次」列表：这次游戏里刷过的车，不用再复制
            spawnRecent.Remove(c.Model);
            spawnRecent.Insert(0, c.Model);
            while (spawnRecent.Count > 8) spawnRecent.RemoveAt(spawnRecent.Count - 1);

            CallCar(tmp, true);
            Log("spawner " + c.Model + " " + c.Label);
        }
        catch (Exception ex) { Notify("~r~刷车失败：" + ex.Message); Log("spawner error: " + ex); }
    }

    // 剪贴板必须从 STA 线程读：SHVDN 的脚本线程不是 STA，直接 Clipboard.GetText() 会抛
    // ThreadStateException / 读回空串，这就是"网页复制了但游戏里说空"的原因
    private static string ReadClipboardText()
    {
        string got = "";
        for (int attempt = 0; attempt < 4 && string.IsNullOrEmpty(got); attempt++)
        {
            try
            {
                Thread th = new Thread(delegate ()
                {
                    try
                    {
                        if (Clipboard.ContainsText()) { got = Clipboard.GetText(); return; }
                        IDataObject d = Clipboard.GetDataObject();
                        if (d == null) return;
                        if (d.GetDataPresent(DataFormats.UnicodeText)) got = (string)d.GetData(DataFormats.UnicodeText);
                        else if (d.GetDataPresent(DataFormats.Text)) got = (string)d.GetData(DataFormats.Text);
                    }
                    catch { }
                });
                th.IsBackground = true;
                th.SetApartmentState(ApartmentState.STA);
                th.Start();
                th.Join(700);          // 剪贴板被别的程序占着时别把游戏卡死
            }
            catch { }
            if (string.IsNullOrEmpty(got)) Thread.Sleep(80);
        }
        return got ?? "";
    }

    // 剪贴板里可能是一串（复制了好几台），也可能夹着网页带出来的多余字符：
// 按空白 / 换行 / 逗号 / 分号 / 竖线切开，逐段剥 carshare: 前缀，留下能通过校验的模型名，顺序去重
    private List<string> ParseClipModels(string raw)
    {
        List<string> outList = new List<string>();
        string txt = (raw ?? "").Replace("\r", "\n").Replace("\t", " ");
        if (txt.Trim().Length == 0) return outList;

        string[] parts = txt.Split(new char[] { '\n', ' ', ',', ';', '|', '"', '\'', '、', '，' },
                                   StringSplitOptions.RemoveEmptyEntries);
        foreach (string p0 in parts)
        {
            string p = p0.Trim().TrimStart('-', '•', '*', '.');
            string low = p.ToLowerInvariant();
            if (low.StartsWith("carshare://")) p = p.Substring(11);
            else if (low.StartsWith("carshare:")) p = p.Substring(9);
            p = p.Trim().Trim('(', ')', '[', ']', '<', '>').ToLowerInvariant();
            if (p.Length == 0) continue;
            if (outList.Contains(p)) continue;

            int hash = 0;
            try { hash = Function.Call<int>(Hash.GET_HASH_KEY, p); }
            catch { hash = 0; }
            if (hash == 0) continue;
            bool ok = false;
            try { ok = Function.Call<bool>(Hash.IS_MODEL_VALID, hash); }
            catch { ok = false; }
            if (!ok) continue;
            outList.Add(p);
            if (outList.Count >= 12) break;     // 最多认 12 台，别让谁粘一大段文本把这一页撑爆
        }
        return outList;
    }

    // 目录里查得到就带中文名 / 分类 / 目录价，查不到就用模型名顶
    private CatCar LookupModel(string model)
    {
        foreach (CatCar c in catalog) { if (c.Model == model) return c; }
        CatCar nc = new CatCar();
        nc.Model = model;
        nc.Label = model;
        nc.Cat = "";
        nc.CatCn = "不在目录里";
        return nc;
    }

    // 副标题用：剪贴板里现在有什么
    private string ClipSummary(List<string> models)
    {
        if (models == null || models.Count == 0) return "";
        if (models.Count == 1) return "剪贴板：「carshare:" + models[0] + "」";
        string s = "剪贴板里 " + models.Count + " 台：";
        for (int i = 0; i < models.Count && i < 3; i++) s += (i == 0 ? "" : "、") + models[i];
        if (models.Count > 3) s += " …";
        return s;
    }

    // ---------------- 从剪贴板刷车 ----------------
    // 只走剪贴板：网页图鉴点「复制刷车串」→ F7 → 这一行 → 确认页
    private void SpawnFromClipboard()
    {
        string raw = ReadClipboardText();
        if ((raw ?? "").Trim().Length == 0)
        {
            clipPeek = "";
            Notify("~y~剪贴板里没有文字：图鉴里点「复制刷车串」再来（复制图片不算）");
            Log("clip empty");
            BuildSpawnMenu();
            return;
        }

        List<string> models = ParseClipModels(raw);
        clipModels = models;
        clipPeek = ClipSummary(models);
        Log("clip parse: " + models.Count + " models [" + string.Join(",", models.ToArray()) + "]");

        if (models.Count == 0)
        {
            Notify("~r~剪贴板里没有认出有效车型名");
            BuildSpawnMenu();
            return;
        }

        if (models.Count == 1)
        {
            clipPickMode = false;
            clipCandidates.Clear();      // 单台就清掉上次多台留下的候选，取消时不会莫名回到旧列表
            AskSpawn(LookupModel(models[0]));
            return;
        }

        // 一次复制了好几台：先列出来让你挑一台
        clipCandidates.Clear();
        foreach (string m in models) clipCandidates.Add(LookupModel(m));
        clipPickMode = true;
        spawnConfirm = false;
        spawnPick = null;
        HidePreview();
        BuildSpawnMenu();
        Notify("~b~剪贴板里有 " + models.Count + " 台车，选一台");
    }

    private void CallCar(CarRec r, bool raw = false)
    {
        try
        {
            if (!Function.Call<bool>(Hash.IS_MODEL_VALID, r.Model)) { Notify("~r~车型不存在"); return; }

            int fee = raw ? feeSpawn : feeCall;
            string feeName = raw ? "刷车" : "叫车";
            if (!CanPay(fee, feeName)) return;

            Ped p = Game.Player.Character;

            // 一次只放一台：只要有一台 CarShare 的车在路上（汽车 / 飞机 / 船 / 摩托都算），
            // 就不许再叫第二台；先把它收回。自己正开着它就提示去「回收本车」
            if (!ReclaimDeployed(p)) return;

            // 独占：库里每台车世界上只允许存在一台。叫车时先把别处的同款收回来
            ReclaimExisting(r);

            Vector3 fwd = p.ForwardVector;
            float dist = (r.Cls == 15 || r.Cls == 16) ? 24f : 9f;   // 飞机直升机放远点，别砸头上
            Vector3 spot = p.Position + fwd * dist;
            if (r.Cls == 15 || r.Cls == 16) spot += new Vector3(0, 0, 4f);

            Vehicle v = null;
            if (r.Cls == 14)      // 船：找最近的水面，不落陆
            {
                Vector3 wp;
                if (!FindWater(p.Position, out wp)) { Notify("~r~附近 400 米内没有水面，叫不出来"); return; }
                spot = wp + new Vector3(0, 0, 0.5f);
                v = World.CreateVehicle(new Model(r.Model), spot, p.Heading);
            }
            else
            {
                // 优先落在最近的可通行路面：避免出现在屋顶、围栏后、水沟或半空
                Vector3 road; float rHead; float rDist;
                if (FindRoadSpot(p.Position, 60f, out road, out rHead, out rDist))
                {
                    v = World.CreateVehicle(new Model(r.Model), road + new Vector3(0, 0, 0.5f), rHead);
                    if (v != null && v.Exists())
                    {
                        Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, v, 5.0f);
                        if (rDist > 8f) Notify("~b~车位落在最近的路上，离你约 " + (int)rDist + " 米");
                    }
                }
                if (v == null || !v.Exists())
                {
                    v = World.CreateVehicle(new Model(r.Model), spot, p.Heading);
                    if (v == null || !v.Exists())
                        v = World.CreateVehicle(new Model(r.Model), p.Position + fwd * (dist + 6f), p.Heading);
                }
            }
            if (v == null || !v.Exists()) { Notify("~r~附近没有空位"); return; }

            if (r.Cls != 14) Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, v, 5.0f);
            if (!raw)
            {
                ReapplyAll(v, r);
                pendingApply.Add(new PaintJob { V = v, Rec = r });   // 下一帧再套一次，防止 GTA 吞掉改装
                if (r.Cust1 || r.Cust2) pendingPaint.Add(new PaintJob { V = v, Rec = r });
            }

            spawned.Add(v.Handle);
            active[KeyOf(r.Model, r.Plate)] = v.Handle;
            deployedHandle = v.Handle;   // 记下这台是"当前在路上"的唯一一台
            deployedVeh = v;
            AddBlip(v, r);
            if (!raw) Touch(r);                // 叫车＝用了一次，列表里立刻排到最前
            Pay(fee, feeName + " " + (raw ? r.DispName : NameOf(r)));
            if (raw) Notify("~g~已刷出：" + r.DispName);
            else Notify("~g~已叫出：" + NameOf(r) + "  " + r.Plate);
            Log("call " + NameOf(r) + " " + r.Plate + " mods=" + r.Mods + " [" + ModDump(r) + "] pc=" + r.PrimColor + " cust1=" + r.Cust1);
        }
        catch (Exception ex)
        {
            Notify("~r~叫车失败：" + ex.Message);
            Log("call error: " + ex);
        }
    }

    private class PaintJob
    {
        public Vehicle V;
        public CarRec Rec;
    }

    private static void ApplyColors(Vehicle v, CarRec r)
    {
        try
        {
            VehicleModCollection m = v.Mods;
            m.PrimaryColor = (VehicleColor)r.PrimColor;
            m.SecondaryColor = (VehicleColor)r.SecColor;
            m.RimColor = (VehicleColor)r.RimColor;
            m.PearlescentColor = (VehicleColor)r.PearlColor;
            m.TrimColor = (VehicleColor)r.TrimColor;
            m.DashboardColor = (VehicleColor)r.DashColor;
            if (r.Cust1) m.CustomPrimaryColor = Color.FromArgb(r.R1, r.G1, r.B1);
            if (r.Cust2) m.CustomSecondaryColor = Color.FromArgb(r.R2, r.G2, r.B2);
        }
        catch { }
    }
    // ---------------- 归还 ----------------
    private void ReturnCurrent()
    {
        try
        {
            Ped p = Game.Player.Character;
            // 在车上＝收当前这台；不在车上＝直接收回"在路上"的那台（人不用上车）
            Vehicle v = (p != null && p.IsInVehicle()) ? p.CurrentVehicle : DeployedVehicle();
            if (v == null) { Notify("~y~现在没有在路上的车"); return; }

            bool known = spawned.Contains(v.Handle);
            if (!known)
            {
                foreach (CarRec r in cars) if (r.Model == v.Model.Hash) { known = true; break; }
            }
            if (!known) { Notify("~y~这辆车不在共享车库里，不归还（防止误删私人车）"); return; }

            // 回收前先把车上的改装写回车库记录，保证下次叫出来还是这个样子
            try { SaveAfterMod(v); } catch { }

            // 人还在车里就先挪到车边，不然会被一起删掉
            if (p != null && p.IsInVehicle() && p.CurrentVehicle.Handle == v.Handle)
            {
                try { p.Position = v.Position + v.RightVector * -2.2f; } catch { }
            }
            RemoveBlip(v.Handle);
            spawned.Remove(v.Handle);
            string plate = "";
            try { plate = v.Mods.LicensePlate; } catch { }
            active.Remove(KeyOf(v.Model.Hash, plate));
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v, true, true);
            int gone = v.Handle;
            v.Delete();
            if (deployedHandle == gone) { deployedHandle = 0; deployedVeh = null; }
            Notify("~g~已归还，车已离场（车库记录还在）");
            pendingRebuild = true;
            Log("return ok");
        }
        catch (Exception ex)
        {
            Notify("~r~归还失败：" + ex.Message);
            Log("return error: " + ex);
        }
    }

    private static void Notify(string s)
    {
        try { GTA.UI.Notification.PostTicker(s, false); } catch { }
    }

    // ---------------- 菜单 ----------------
    private void BuildMenus()
    {
        try
        {
            bool wasVisible = mainMenu != null && mainMenu.Visible;
            if (mainMenu != null) pool.Remove(mainMenu);

            Ped ped = Game.Player.Character;
            bool inCar = ped != null && ped.IsInVehicle();

            Vehicle curV = inCar ? ped.CurrentVehicle : null;
            // 不在车上也能用：当前车辆页 / 车辆展示 / 外观改装 / 回收 全部挂到"在路上"的那台 CarShare 车上
            bool remoteCar = false;
            if (curV == null)
            {
                Vehicle dv0 = DeployedVehicle();
                if (dv0 != null) { curV = dv0; remoteCar = true; }
            }

            int onRoad = 0;
            foreach (CarRec r0 in cars) if (OnRoad(r0)) onRoad++;

            // 标题只用固定短串：长标题在部分分辨率下会被 LemonUI 放大到溢出，
            // 具体在哪个页面一律写进下面的小字副标题
            string mTitle = "CarShare";
            string mSec, mSub;
            if (view == 5)
            {
                int bn = 0;
                foreach (CarRec r0 in cars) if (BrandOf(r0) == brandFilter) bn++;
                mSec = "按品牌 · " + (brandFilter.Length > 0 ? brandFilter : "品牌");
                mSub = bn + " 台";
            }
            else
            {
                mSec = view == 1 ? "摩托"
                     : view == 2 ? "飞行器"
                     : view == 3 ? "船艇"
                     : view == 4 ? "按品牌"
                     : view == 6 ? "危险操作"
                     : view == 7 ? (remoteCar ? "在路上的车" : "当前车辆")
                     : view == 8 ? "收藏"
                     : view == 9 ? "展示"
                     : view == 13 ? "改装 · 档位"
                     : view == 12 ? "改装"
                     : view == 11 ? (showTarget == 1 ? "展示 · 引擎" : showTarget == 2 ? "展示 · 车灯" : "展示 · 敞篷")
                     : view == 10 ? "展示 · 部件"
                     : "全部车辆";
                mSub = "共 " + cars.Count + " 台";
                if (view == 13) mSub = "选档位";
                else if (view == 12) mSub = "选部位";
                else if (view == 14) mSub = "涂装 / 主色 / 副色 / 珠光";
                else if (view == 15) mSub = colorTarget == 1 ? "主色 · 选色系" : colorTarget == 2 ? "副色 · 选色系" : "珠光 · 选色系";
                else if (view == 16) mSub = PaintGroups[colorGroup].Name + " · " + PaintGroups[colorGroup].Colors.Length + " 色";
                else if (view == 18) mSub = "防爆 / 防弹（只对当前这台）";
                if ((view <= 3 || view == 5 || view == 7 || view == 8) && onRoad > 0) mSub += " · 在路上 " + onRoad;
            }
            if (view == 0) mSub += "　·　F7 刷车器";
            mainMenu = new NativeMenu(mTitle, mSec + "　·　" + mSub);
            mainMenu.ItemCount = CountVisibility.Always;
            mainMenu.MaxItems = 11;
            mainMenu.HeaderBehavior = HeaderBehavior.ShowIfRequired;

            // 第 0 行永远是个不干活的占位行：开菜单那一下的 A 会被 LemonUI 当成"确认"，
            // 落到第一台车上就会直接把车叫出来（收藏车在最上面时尤其明显）
            AddDummyRow();

            int curModel = -1; string curPlate = "";
            if (curV != null && curV.Exists())
            {
                curModel = curV.Model.Hash;
                try { curPlate = curV.Mods.LicensePlate; } catch { }
            }
            CarRec curRec = null;
            foreach (CarRec r0 in cars)
                if (curPlate.Length > 0 && r0.Model == curModel && r0.Plate == curPlate) { curRec = r0; break; }
            bool curInLib = curRec != null;

            // 销毁确认状态只在「危险操作」页里有效，离开就作废
            if (pendingDestroy != null && view != 6) pendingDestroy = null;

            List<CarRec> orderedAll = Ordered();
            List<CarRec> listCar = new List<CarRec>();
            List<CarRec> listBike = new List<CarRec>();
            List<CarRec> listAir = new List<CarRec>();
            List<CarRec> listBoat = new List<CarRec>();
            foreach (CarRec r0 in orderedAll)
            {
                switch (CatOf(r0.Cls))
                {
                    case 1: listBike.Add(r0); break;
                    case 2: listAir.Add(r0); break;
                    case 3: listBoat.Add(r0); break;
                    default: listCar.Add(r0); break;
                }
            }

            // 收藏页不按车型分组，纯粹按最近使用排序（刚开过的排最上面）
            List<CarRec> favList = new List<CarRec>();
            foreach (CarRec r0 in cars) if (r0.Fav == 1) favList.Add(r0);
            SortByRecent(favList);

            // 当前车辆页：收藏 / 保存 / 回收 / 修复 / 外观改装 → 满改 / 展示 / 删除 / 返回
            if (view == 7)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的车", "坐进一台车，或者先叫一台出来"));
                }
                else
                {
                    bool favNow = curRec != null && curRec.Fav == 1;
                    NativeItem favIt = new NativeItem(favNow ? "★ 取消收藏" : "☆ 收藏本车", D0);
                    favIt.Enabled = curRec != null;
                    CarRec fc = curRec;
                    favIt.Activated += delegate
                    {
                        if (fc == null) return;
                        fc.Fav = fc.Fav == 1 ? 0 : 1;
                        SaveCars();
                        pendingRebuild = true;
                    };
                    try
                    {
                        favIt.Colors.TitleNormal = FavGold;
                        favIt.Colors.TitleHovered = Color.FromArgb(255, 120, 78, 0);
                    }
                    catch { }
                    mainMenu.Add(favIt);

                    NativeItem save = new NativeItem(curInLib ? "保存本车" : "存入本车", "把这个样子记进车库");
                    save.Activated += delegate { StoreCurrent(); pendingRebuild = true; };
                    mainMenu.Add(save);

                    NativeItem giveBack = new NativeItem("回收本车", "车离场，记录留着");
                    giveBack.Activated += delegate { ReturnCurrent(); pendingRebuild = true; };
                    mainMenu.Add(giveBack);

                    NativeItem repair = new NativeItem("修复（" + Cash(feeRepair) + "）", "修好、洗净、油加满");
                    repair.Activated += delegate { RepairCurrent(); pendingRebuild = true; };
                    mainMenu.Add(repair);

                    // 外观改装紧跟在修复后面：改外观是这里第二常用的功能
                    NativeItem tune = new NativeItem("外观改装", "保险杠 / 尾翼 / 引擎盖 / 排气 等，每个件 " + Cash(feeMod));
                    tune.Activated += delegate { view = 12; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(tune);

                    mainMenu.Add(new NativeSeparatorItem());

                    NativeItem maxp = new NativeItem("一键满改（性能 + 防御）" + "（" + Cash(feeMaxPerf) + "）", "引擎 / 刹车 / 变速箱 / 涡轮 / 装甲，全部顶到最高档");
                    maxp.Activated += delegate { MaxPerfManual(); };
                    mainMenu.Add(maxp);

                    // 氮气开关就摆在满改下面：车上的涡轮装了没有，直接决定 CarNitro 喷不喷
                    bool nitroOn = false, hasTurboSlot = false;
                    try
                    {
                        if (curV != null && curV.Exists())
                        {
                            EnsureKit(curV);
                            hasTurboSlot = TurboCount(curV) > 0;
                            nitroOn = hasTurboSlot && TurboIndex(curV) >= 0;
                            Log("turbo check: model=" + curV.Model.Hash + " slot=" + hasTurboSlot + " on=" + nitroOn + " " + SlotProbe(curV));
                        }
                    }
                    catch { }
                    NativeItem nitroIt = new NativeItem("氮气：" + (nitroOn ? "开（涡轮已装）" : "关（涡轮原厂）"),
                        hasTurboSlot ? "点一下切换：装上涡轮＝按住左Shift（手柄按你设的氮气键）有氮气；退回原厂＝没氮气"
                                     : "这台车探不到涡轮槽，点一下照样现场强装（外观件会原样写回）");
                    // 不再置灰：探针读不到也允许点，点了现场真装，装不上会明说
                    nitroIt.Enabled = true;
                    nitroIt.Activated += delegate { ToggleNitro(curV); };
                    mainMenu.Add(nitroIt);

                    int curCls7 = -1;
                    try { curCls7 = Function.Call<int>(Hash.GET_VEHICLE_CLASS, curV); } catch { }
                    bool isAir7 = CatOf(curCls7) == 2;

                    NativeItem pfIt = new NativeItem("防护（防爆 / 防弹）", "只对现在这台生效，收车 / 换车就失效");
                    pfIt.Activated += delegate { view = 18; pendingRebuild = true; holdIdx = 0; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(pfIt);

                    NativeItem airIt = new NativeItem("飞机涂装 / 颜色", isAir7 ? "涂装、主色、副色、珠光" : "只有固定翼和直升机可以改");
                    airIt.Enabled = isAir7;
                    airIt.Activated += delegate { view = 14; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(airIt);

                    NativeItem show = new NativeItem("车辆展示", "车门 / 引擎盖 / 车灯 / 敞篷");
                    show.Activated += delegate { view = 9; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(show);

                    NativeItem del = new NativeItem("⚠ 删除本车…",
                        curRec != null ? "记录和车一起删，进下一页要连按两次" : "这辆车还没入库");
                    del.Enabled = curRec != null;
                    del.Activated += delegate
                    {
                        view = 6;
                        pendingDestroy = null;
                        dangerUnlockAt = Game.GameTime + 900;
                        pendingRebuild = true;
                        navLockUntil = Game.GameTime + 200;
                    };
                    try
                    {
                        del.Colors.TitleNormal = Color.FromArgb(255, 190, 40, 40);
                        del.Colors.TitleHovered = Color.FromArgb(255, 130, 20, 20);
                    }
                    catch { }
                    mainMenu.Add(del);
                }

                mainMenu.Add(new NativeSeparatorItem());

                NativeItem back7 = new NativeItem("← 返回车库", D0);
                back7.Activated += delegate { view = 0; holdIdx = 1; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back7);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (current car view)");
                return;
            }

            // 收藏车辆页（二级）
            if (view == 8)
            {
                NativeItem back8 = new NativeItem("← 返回车库", D0);
                back8.Activated += delegate { view = 0; holdIdx = 1; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back8);
                mainMenu.Add(new NativeSeparatorItem());

                int fi = 0;
                foreach (CarRec rec in favList)
                {
                    if (rec.Fav != 1) continue;
                    fi++;
                    mainMenu.Add(MakeCarRow(mainMenu, rec, fi, curModel, curPlate, inCar));
                }
                if (fi == 0)
                    mainMenu.Add(new NativeItem("还没有收藏的车", "在「当前车辆」里收藏"));

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (favorites view), n=" + fi);
                return;
            }

            // 展示页（三级入口）：部件 / 引擎 / 车灯 / 敞篷
            if (view == 9)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的车", "展示作用在你在车上那台，或在路上的那台"));
                }
                else
                {
                    int veh = curV.Handle;

                    NativeItem parts = new NativeItem("部件：车门 / 引擎盖 / 后备箱", "单独开关每个门和盖");
                    parts.Activated += delegate { view = 10; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(parts);

                    NativeItem eng = new NativeItem("引擎：着车 / 熄火", "原地着车听怠速");
                    eng.Activated += delegate { showTarget = 1; view = 11; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(eng);

                    NativeItem lights = new NativeItem("车灯：开 / 关", "夜里看灯");
                    lights.Activated += delegate { showTarget = 2; view = 11; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(lights);

                    NativeItem roof = new NativeItem("敞篷：收起 / 升起", "敞篷车才有反应");
                    roof.Activated += delegate { showTarget = 3; view = 11; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(roof);
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back9 = new NativeItem("← 返回当前车辆", D0);
                back9.Activated += delegate { view = 7; pendingRebuild = true; holdIdx = 8; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back9);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (showcase hub view)");
                return;
            }

            // 部件页：逐个开关车门 / 引擎盖 / 后备箱
            if (view == 10)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的车", "坐进一台车，或者先叫一台出来"));
                }
                else
                {
                    int veh = curV.Handle;
                    mainMenu.Add(MakeDoorItem(veh, 0, "左前门"));
                    mainMenu.Add(MakeDoorItem(veh, 1, "右前门"));
                    mainMenu.Add(MakeDoorItem(veh, 2, "左后门"));
                    mainMenu.Add(MakeDoorItem(veh, 3, "右后门"));
                    mainMenu.Add(MakeDoorItem(veh, 4, "引擎盖"));
                    mainMenu.Add(MakeDoorItem(veh, 5, "后备箱"));
                    mainMenu.Add(new NativeSeparatorItem());

                    NativeItem allShut = new NativeItem("全部关上", "一键全关，开车前按");
                    allShut.Activated += delegate
                    {
                        for (int di = 0; di < 8; di++) SetDoorOpen(veh, di, false);
                    };
                    mainMenu.Add(allShut);

                    NativeItem allOpen = new NativeItem("全部打开", "拍照用，行驶中会自己关");
                    allOpen.Activated += delegate
                    {
                        for (int di = 0; di < 8; di++) SetDoorOpen(veh, di, true);
                    };
                    mainMenu.Add(allOpen);
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back10 = new NativeItem("← 返回展示", D0);
                back10.Activated += delegate { view = 9; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back10);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (parts view)");
                return;
            }

            // 展示·单项页：引擎 / 车灯 / 敞篷，都只给「开」「关」两个动作，不读状态
            if (view == 11)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的车", "坐进一台车，或者先叫一台出来"));
                }
                else
                {
                    int veh = curV.Handle;

                    if (showTarget == 1)
                    {
                        NativeItem on = new NativeItem("着车", D0);
                        on.Activated += delegate
                        {
                            try { Function.Call(Hash.SET_VEHICLE_ENGINE_ON, veh, true, true, false); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(on);

                        NativeItem off = new NativeItem("熄火", D0);
                        off.Activated += delegate
                        {
                            try { Function.Call(Hash.SET_VEHICLE_ENGINE_ON, veh, false, true, false); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(off);
                    }
                    else if (showTarget == 2)
                    {
                        NativeItem on = new NativeItem("打开车灯", D0);
                        on.Activated += delegate
                        {
                            try { Function.Call(Hash.SET_VEHICLE_LIGHTS, veh, 1); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(on);

                        NativeItem off = new NativeItem("关掉车灯", D0);
                        off.Activated += delegate
                        {
                            try { Function.Call(Hash.SET_VEHICLE_LIGHTS, veh, 0); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(off);
                    }
                    else
                    {
                        NativeItem down = new NativeItem("收起车顶", D0);
                        down.Activated += delegate
                        {
                            try { Function.Call(Hash.LOWER_CONVERTIBLE_ROOF, veh, true); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(down);

                        NativeItem up = new NativeItem("升起车顶", D0);
                        up.Activated += delegate
                        {
                            try { Function.Call(Hash.RAISE_CONVERTIBLE_ROOF, veh, true); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(up);
                    }
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back11 = new NativeItem("← 返回展示", D0);
                back11.Activated += delegate { view = 9; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back11);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (showcase target view " + showTarget + ")");
                return;
            }

            // 改装页：列出这台车所有可用改装槽（绕过改装店的剧情解锁锁）
            if (view == 12)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的车", "坐进一台车，或者先叫一台出来"));
                }
                else
                {
                    Vehicle v12 = curV;
                    EnsureKit(v12);
                    VehicleModCollection m12 = v12.Mods;
                    // 这里绝对不能调 InstallModKit：SET_VEHICLE_MOD_KIT 会把已经装好的改装件
                    // 重置成套件默认值，等于每进一次改装列表就把上一件改的东西抹掉

                    int added = 0;
                    int row = 0;
                    foreach (VehicleModType t in ModOrder)
                    {
                        int cnt = 0, cur = -1;
                        if ((int)t == 18)
                        {
                            cnt = TurboCount(v12);
                            cur = TurboIndex(v12) >= 0 ? 0 : -1;
                        }
                        else
                        try
                        {
                            if (m12.Contains(t))
                            {
                                VehicleMod md = m12[t];
                                cnt = md.Count;
                                cur = md.Index;
                            }
                        }
                        catch { }
                        if (cnt <= 1) continue;                    // 只有原厂一档＝没得选，不占位置
                        added++;
                        VehicleModType tt = t;
                        if ((int)tt == modSlot) slotRow = row;      // 记住这一行，回来时光标停这儿
                        NativeItem it = new NativeItem(ModName(tt), D0);
                        it.Activated += delegate { modSlot = (int)tt; slotBackView = 12; view = 13; pendingRebuild = true; holdIdx = -1; navLockUntil = Game.GameTime + 200; };
                        mainMenu.Add(it);
                        row++;
                    }

                    if (added == 0)
                        mainMenu.Add(new NativeItem("这台车没有可用改装槽", "套件装不上或这台车本身就是纯外观件车型"));
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back12 = new NativeItem("← 返回当前车辆", D0);
                back12.Activated += delegate { view = 7; pendingRebuild = true; holdIdx = 4; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back12);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = holdIdx >= 0 ? holdIdx : 0; }
                Log("menu built (tune view)");
                return;
            }

            // 某一个改装槽的所有档位（光标停在哪档，车当场就变成哪档）
            if (view == 13)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的车", "坐进一台车，或者先叫一台出来"));
                }
                else
                {
                    Vehicle v13 = curV;
                    VehicleModType t13 = (VehicleModType)modSlot;
                    int cnt = 0, cur = -1;
                    if ((int)t13 == 18)
                    {
                        cnt = TurboCount(v13);
                        int ti = TurboIndex(v13);
                        cur = ti >= 0 ? 0 : -1;              // 0 = 原厂，菜单里按"不装"处理
                    }
                    else
                    try
                    {
                        if (v13.Mods.Contains(t13))
                        {
                            VehicleMod md = v13.Mods[t13];
                            cnt = md.Count;
                            cur = md.Index;
                        }
                    }
                    catch { }

                    Vehicle sv13 = curV;
                    VehicleModType st13 = (VehicleModType)modSlot;
                    NativeItem stock = new NativeItem("原厂 / 不装" + (cur < 0 ? "　✓ 现在是这个" : ""), D0);
                    stock.Activated += delegate { ApplyMod(sv13, st13, -1); holdIdx = 0; };
                    mainMenu.Add(stock);

                    for (int i = 0; i < cnt; i++)
                    {
                        int lv = i;
                        NativeItem it = new NativeItem("第 " + (i + 1) + " 档" + (cur == i ? "　✓ 现在是这个" : ""),
                            D0);
                        it.Activated += delegate { ApplyMod(sv13, st13, lv); holdIdx = lv + 1; };
                        mainMenu.Add(it);
                    }
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back13 = new NativeItem(slotBackView == 14 ? "← 返回飞机外观" : "← 返回改装列表", D0);
                int backTo = slotBackView;
                int backRow = slotBackView == 14 ? -1 : slotRow;
                back13.Activated += delegate { view = backTo; pendingRebuild = true; holdIdx = backRow; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back13);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);

                // 这里不再做"光标一动就换件"的实时预览：
                // 那是光标事件里偷偷写 SET_VEHICLE_MOD，跟回车写入互相打架，
                // 菜单一重建（光标被设到第 0 行「原厂/不装」）就把刚装的件拆掉，
                // 表现就是"改了尾翼/引擎盖没生效，过一会儿还自己变回去"。
                // 现在只有回车会写，写完立刻回读并落库，行为可预测。

                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = holdIdx >= 0 ? holdIdx : 0; }
                Log("menu built (tune slot view " + modSlot + ")");
                return;
            }

            // 飞机外观：涂装 / 主色 / 副色 / 珠光（只对固定翼和直升机开放）
            if (view == 14)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的飞机", "先把飞机叫出来，或者坐进去"));
                }
                else
                {
                    Vehicle v14 = curV;
                    VehicleModCollection m14 = v14.Mods;

                    int cntLiv = 0, curLiv = -1;
                    try
                    {
                        if (m14.Contains(VehicleModType.Livery))
                        {
                            cntLiv = m14[VehicleModType.Livery].Count;
                            curLiv = m14[VehicleModType.Livery].Index;
                        }
                    }
                    catch { }

                    NativeItem liv = new NativeItem("涂装 / 图案",
                        cntLiv > 1
                            ? ("共 " + cntLiv + " 款" + (curLiv >= 0 ? "，现在是第 " + (curLiv + 1) + " 款" : ""))
                            : "这台机体是整张贴图，没有涂装槽");
                    liv.Enabled = cntLiv > 1;
                    liv.Activated += delegate
                    {
                        modSlot = (int)VehicleModType.Livery;
                        slotBackView = 14;
                        view = 13;
                        pendingRebuild = true;
                        holdIdx = -1;
                        navLockUntil = Game.GameTime + 200;
                    };
                    mainMenu.Add(liv);

                    int pnow = 0, snow = 0, penow = 0;
                    try
                    {
                        pnow = (int)m14.PrimaryColor;
                        snow = (int)m14.SecondaryColor;
                        penow = (int)m14.PearlescentColor;
                    }
                    catch { }

                    NativeItem prim = new NativeItem("主色", "现在是 " + PaintName(pnow));
                    prim.Activated += delegate { colorTarget = 1; view = 15; pendingRebuild = true; holdIdx = -1; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(prim);

                    NativeItem sec = new NativeItem("副色", "现在是 " + PaintName(snow));
                    sec.Activated += delegate { colorTarget = 2; view = 15; pendingRebuild = true; holdIdx = -1; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(sec);

                    NativeItem pearl = new NativeItem("珠光", "现在是 " + PaintName(penow));
                    pearl.Activated += delegate { colorTarget = 3; view = 15; pendingRebuild = true; holdIdx = -1; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(pearl);
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back14 = new NativeItem("← 返回当前车辆", D0);
                back14.Activated += delegate { view = 7; pendingRebuild = true; holdIdx = 8; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back14);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (air paint view)");
                return;
            }

            // 色系（先选大类，再选具体颜色，避免 60 多个色挤成一长条）
            if (view == 15)
            {
                string head = colorTarget == 1 ? "主色" : colorTarget == 2 ? "副色" : "珠光";
                for (int g = 0; g < PaintGroups.Length; g++)
                {
                    int gi = g;
                    NativeItem it = new NativeItem(head + " · " + PaintGroups[g].Name, PaintGroups[g].Colors.Length + " 个颜色");
                    it.Activated += delegate { colorGroup = gi; view = 16; pendingRebuild = true; holdIdx = -1; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(it);
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back15 = new NativeItem("← 返回飞机外观", D0);
                back15.Activated += delegate { view = 14; pendingRebuild = true; holdIdx = colorTarget; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back15);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (paint group view) target=" + colorTarget);
                return;
            }

            // 某个色系里的具体颜色
            if (view == 16)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的飞机", D0));
                }
                else
                {
                    Vehicle v16 = curV;
                    int t16 = colorTarget;
                    PaintGroup gp = PaintGroups[colorGroup];
                    int now = 0;
                    try
                    {
                        now = t16 == 1 ? (int)v16.Mods.PrimaryColor
                            : t16 == 2 ? (int)v16.Mods.SecondaryColor
                            : (int)v16.Mods.PearlescentColor;
                    }
                    catch { }

                    for (int i = 0; i < gp.Colors.Length; i++)
                    {
                        VehicleColor c = gp.Colors[i];
                        NativeItem it = new NativeItem(gp.Names[i] + ((int)c == now ? "　✓ 现在是这个" : ""), D0);
                        it.Activated += delegate { ApplyPaletteColor(v16, t16, c); };
                        mainMenu.Add(it);
                    }
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back16 = new NativeItem("← 返回色系", D0);
                back16.Activated += delegate { view = 15; pendingRebuild = true; holdIdx = colorGroup; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back16);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (paint view) group=" + colorGroup + " target=" + colorTarget);
                return;
            }

            // 防护档：0 关 / 1 防爆 / 2 防爆+防弹
            if (view == 18)
            {
                if (curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没有可操作的车", "坐进一台车，或者先叫一台出来"));
                }
                else
                {
                    Vehicle v18 = curV;
                    string[] pnames = { "关（原版）", "防爆（机体炸不坏）", "防爆 + 防弹（机体不吃子弹）" };
                    string[] pdescs = {
                        "恢复游戏原版：撞了照样掉血，导弹照样能炸",
                        "载具实体不受爆炸伤害；驾驶员照样会被打死，撞地撞楼照样损坏",
                        "在防爆基础上机体不吃子弹；最接近无敌，个别任务判定可能被卡住"
                    };
                    for (int lv = 0; lv < 3; lv++)
                    {
                        int level = lv;
                        NativeItem it = new NativeItem(pnames[lv], pdescs[lv]);
                        it.Activated += delegate { SetProofLevel(v18, level); };
                        mainMenu.Add(it);
                    }
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back18 = new NativeItem("← 返回当前车辆", D0);
                back18.Activated += delegate { view = 7; pendingRebuild = true; holdIdx = 7; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back18);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = holdIdx >= 0 && holdIdx < 3 ? holdIdx : 0; }
                Log("menu built (proof view)");
                return;
            }

            // 危险操作页：只有返回 + 删除，删除要连按两次（3 秒窗口）
            if (view == 6)
            {
                NativeItem backD = new NativeItem("← 返回当前车辆", D0);
                backD.Activated += delegate
                {
                    view = 7;
                    pendingDestroy = null;
                    pendingRebuild = true;
                    navLockUntil = Game.GameTime + 200;
                };
                mainMenu.Add(backD);
                mainMenu.Add(new NativeSeparatorItem());

                if (pendingDestroy != null)
                {
                    CarRec pd = pendingDestroy;
                    NativeItem confirm = new NativeItem("⚠ 确认删除：" + NameOf(pd) + "　" + pd.Plate,
                        "再按一次就真删：车库记录 + 世界上这台车 + 地图图标，不可恢复");
                    confirm.Activated += delegate
                    {
                        pendingDestroy = null;
                        DestroyCar(pd);
                        view = 0;
                        pendingRebuild = true;
                        navLockUntil = Game.GameTime + 200;
                    };
                    try
                    {
                        confirm.Colors.TitleNormal = Color.FromArgb(255, 190, 40, 40);
                        confirm.Colors.TitleHovered = Color.FromArgb(255, 130, 20, 20);
                    }
                    catch { }
                    mainMenu.Add(confirm);

                    NativeItem cancel = new NativeItem("取消（不删）", D0);
                    cancel.Activated += delegate
                    {
                        pendingDestroy = null;
                        pendingRebuild = true;
                        Notify("~g~已取消，没有删除");
                    };
                    mainMenu.Add(cancel);
                }
                else
                {
                    // 不再有"进页面冷却"：以前 Enabled 在构建那一刻就被冷却算死，
                    // 之后不重建菜单，所以这一项永远是灰的（点了没反应），现在只判有没有入库
                    bool ready = curRec != null;
                    NativeItem del = new NativeItem("删除当前车（记录 + 车辆）",
                        !ready ? "这辆车还没入库，先「保存本车」才能删"
                               : (deleteConfirm ? "按一次先准备，再按一次才真删"
                                                : "按一次直接删：车库记录 + 世界上这台车 + 地图图标，不可恢复"));
                    del.Enabled = ready;
                    CarRec dc2 = curRec;
                    del.Activated += delegate
                    {
                        if (dc2 == null) return;
                        if (deleteConfirm)
                        {
                            pendingDestroy = dc2;
                            pendingRebuild = true;
                            navLockUntil = Game.GameTime + 200;
                            Notify("~y~再按一次才真删");
                        }
                        else
                        {
                            DestroyCar(dc2);
                            view = 0;
                            pendingRebuild = true;
                            navLockUntil = Game.GameTime + 200;
                        }
                    };
                    mainMenu.Add(del);
                }

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (danger view)");
                return;
            }

            // 品牌一览：每个品牌一行，回车进入该品牌
            if (view == 4)
            {
                NativeItem back0 = new NativeItem("← 返回车库", D0);
                back0.Activated += delegate { view = 0; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back0);
                mainMenu.Add(new NativeSeparatorItem());

                List<string> brands = BrandList();
                if (brands.Count == 0)
                    mainMenu.Add(new NativeItem("车库里还没有车", "坐进一台车就能存"));
                foreach (string b in brands)
                {
                    int bn = 0;
                    foreach (CarRec r0 in cars) if (BrandOf(r0) == b) bn++;

                    NativeItem bi = new NativeItem(b + "（" + bn + "）", D0);
                    string pb = b;
                    bi.Activated += delegate { brandFilter = pb; view = 5; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    try
                    {
                        bi.Colors.TitleNormal = Color.FromArgb(255, 245, 245, 245);
                        bi.Colors.TitleHovered = Color.Black;
                    }
                    catch { }
                    mainMenu.Add(bi);
                }

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (brands " + brands.Count + "), cars=" + cars.Count);
                return;
            }

            // 某品牌的车
            if (view == 5)
            {
                NativeItem backB = new NativeItem("← 返回品牌一览", D0);
                backB.Activated += delegate { view = 4; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(backB);
                mainMenu.Add(new NativeSeparatorItem());

                int bci = 0;
                foreach (CarRec rec in orderedAll)
                {
                    if (BrandOf(rec) != brandFilter) continue;
                    bci++;
                    mainMenu.Add(MakeCarRow(mainMenu, rec, bci, curModel, curPlate, inCar));
                }
                if (bci == 0)
                    mainMenu.Add(new NativeItem("这个品牌已经没有车了", D0));

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (brand " + brandFilter + "), cars=" + bci);
                return;
            }

            // 分类视图：只列这一类，第一行是返回（不走 LemonUI 子菜单，避免回车/手柄进不去）
            if (view != 0)
            {
                List<CarRec> src = view == 1 ? listBike : view == 2 ? listAir : listBoat;

                NativeItem back = new NativeItem("← 返回车库", D0);
                back.Activated += delegate { view = 0; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back);
                mainMenu.Add(new NativeSeparatorItem());

                if (src.Count == 0)
                    mainMenu.Add(new NativeItem("这一类还没有车", D0));
                int ci = 0;
                foreach (CarRec rec in src)
                {
                    ci++;
                    mainMenu.Add(MakeCarRow(mainMenu, rec, ci, curModel, curPlate, inCar));
                }

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (view " + view + "), cars=" + cars.Count);
                return;
            }

            // ① 当前车辆（坐进车里，或者有车在路上）：保存 / 回收 / 修复 / 收藏 / 外观改装 / 展示 / 删除 都收进二级页
            if (curV != null)
            {
                string curName = curRec != null ? NameOf(curRec) : "未入库";
                NativeItem curEntry = new NativeItem((inCar ? "当前车辆：" : "在路上的车：") + curName + "　" + curPlate, D0);
                curEntry.Activated += delegate
                {
                    view = 7;
                    pendingDestroy = null;
                    pendingRebuild = true;
                    navLockUntil = Game.GameTime + 200;
                };
                mainMenu.Add(curEntry);
            }

            // ② 收藏车辆（二级页，不再把收藏车平铺在最上面）
            int favCount = 0;
            foreach (CarRec r0 in orderedAll) if (r0.Fav == 1) favCount++;
            if (favCount > 0)
            {
                NativeItem favEntry = new NativeItem("★ 收藏车辆（" + favCount + "）", D0);
                favEntry.Activated += delegate { view = 8; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                try
                {
                    favEntry.Colors.TitleNormal = FavGold;
                    favEntry.Colors.TitleHovered = Color.FromArgb(255, 120, 78, 0);
                }
                catch { }
                mainMenu.Add(favEntry);
            }
            else
            {
                // 没有收藏也留一行占位，菜单结构固定，不会时有时无
                mainMenu.Add(new NativeItem("★ 收藏车辆（0）", D0));
            }

            // ③ 分类入口：摩托 / 飞行器 / 船艇 / 按品牌
            bool anyCat = false;
            if (listBike.Count > 0) { mainMenu.Add(MakeCatEntry(1, "摩托 / 两轮", listBike.Count)); anyCat = true; }
            if (listAir.Count > 0) { mainMenu.Add(MakeCatEntry(2, "飞行器", listAir.Count)); anyCat = true; }
            if (listBoat.Count > 0) { mainMenu.Add(MakeCatEntry(3, "船艇", listBoat.Count)); anyCat = true; }
            List<string> brandNames = BrandList();
            if (brandNames.Count > 1)
            {
                NativeItem brandEntry = new NativeItem("按品牌浏览（" + brandNames.Count + " 个品牌）",
                    D0);
                brandEntry.Activated += delegate { view = 4; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(brandEntry);
                anyCat = true;
            }
            if (anyCat) mainMenu.Add(new NativeSeparatorItem());

            if (cars.Count == 0)
                mainMenu.Add(new NativeItem("车库是空的", D0));
            int k = 0;
            foreach (CarRec rec in listCar)
            {
                if (rec.Fav == 1) continue;   // 收藏车在「收藏车辆」二级页里
                k++;
                mainMenu.Add(MakeCarRow(mainMenu, rec, k, curModel, curPlate, inCar));
            }

            NativeItem pvTog = new NativeItem("车辆预览：" + (previewOn ? "开" : "关"),
                "光标停在车名上时，摆一台实体车给你看");
            pvTog.Activated += delegate
            {
                previewOn = !previewOn;
                HidePreview();
                SaveSettings();
                pendingRebuild = true;
                Notify(previewOn ? "~g~预览已开启" : "~y~预览已关闭");
            };
            mainMenu.Add(pvTog);

            NativeItem reload = new NativeItem("重新读取车库文件", D0);
            reload.Activated += delegate
            {
                LoadCars();
                pendingRebuild = true;
                Notify("~g~已重新读取，" + cars.Count + " 台");
            };
            mainMenu.Add(reload);

            mainMenu.SelectedIndexChanged += OnMenuSelection;


            pool.Add(mainMenu);
            if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
            Log("menu built, cars=" + cars.Count);
        }
        catch (Exception ex) { Log("buildMenus: " + ex); }
    }

    // 大类：0 汽车 1 摩托 2 飞行器 3 船艇
    private static int CatOf(int cls)
    {
        if (cls == 8 || cls == 13) return 1;
        if (cls == 14) return 3;
        if (cls == 15 || cls == 16) return 2;
        return 0;
    }

    private NativeItem MakeCarRow(NativeMenu owner, CarRec rec, int idx, int curModel, string curPlate, bool inCar)
    {
        bool isCur = curPlate != null && curPlate.Length > 0 && rec.Model == curModel && rec.Plate == curPlate;
        bool pin = rec.Fav == 1;

        // 右侧小字只留状态：是否在路上 / 是不是当前这台
        string alt = "";
        if (OnRoad(rec)) alt = "在路上";
        if (isCur) alt = alt.Length > 0 ? "★  " + alt : "★";

        string desc = RowDesc(rec);
        // 只写"会做什么"，不写代码逻辑（以前那句「回车＝更新本车记录」纯属废话）
        if (isCur) desc += "　·　当前这台";
        else if (inCar) desc += "　·　回车换车";
        else desc += "　·　回车叫车（" + Cash(feeCall) + "）";

        NativeItem it = new NativeItem((pin ? "★ " : "") + NameOf(rec), desc, alt);
        it.Tag = rec;
        try
        {
            it.Colors.TitleNormal = pin ? FavGold : RowBlue;
            it.Colors.TitleHovered = pin ? Color.FromArgb(255, 120, 78, 0) : RowBlueHover;
        }
        catch { }

        NativeMenu own = owner;
        CarRec picked = rec;
        it.Activated += delegate
        {
            own.Visible = false;
            if (mainMenu != null) mainMenu.Visible = false;
            SwitchTo(picked);
            pendingRebuild = true;
        };
        return it;
    }

    // 第 0 行的占位行：什么都不做，只用来吃掉"开菜单那一下的确认键"
    private void AddDummyRow()
    {
        NativeItem dummy = new NativeItem("↑↓ 选择 · 回车 使用", D0);
        try
        {
            dummy.Colors.TitleNormal = Color.FromArgb(255, 120, 120, 120);
            dummy.Colors.TitleHovered = Color.FromArgb(255, 90, 90, 90);
        }
        catch { }
        mainMenu.Add(dummy);
    }

    // 展示页用的单个部件：回车＝立刻打开（收回用「全部关上」或再点一次）
    private NativeItem MakeDoorItem(int veh, int door, string title)
    {
        NativeItem it = new NativeItem("打开 · " + title, D0);
        int d = door; int h = veh;
        it.Activated += delegate
        {
            SetDoorOpen(h, d, true);
        };
        return it;
    }

    private static void SetDoorOpen(int veh, int door, bool open)
    {
        try
        {
            if (open) Function.Call(Hash.SET_VEHICLE_DOOR_OPEN, veh, door, false, true);
            else Function.Call(Hash.SET_VEHICLE_DOOR_SHUT, veh, door, true);
        }
        catch { }
    }

    // 分类入口：回车直接切视图（不用 LemonUI 子菜单，键盘和手柄都能进）
    private NativeItem MakeCatEntry(int target, string title, int count)
    {
        NativeItem it = new NativeItem(title + "（" + count + "）", D0);
        it.Activated += delegate
        {
            view = target;
            pendingRebuild = true;
            navLockUntil = Game.GameTime + 200;
        };
        try { it.Colors.TitleNormal = Color.FromArgb(255, 245, 245, 245); it.Colors.TitleHovered = Color.Black; } catch { }
        return it;
    }

    private string RowDesc(CarRec r)
    {
        StringBuilder sb = new StringBuilder();
        string mk = MakeName(r.Model);
        sb.Append(mk.Length > 0 ? mk : "未知车厂");
        string rn;
        if (realNameOn && realNames.TryGetValue(r.Model, out rn) && !string.IsNullOrEmpty(r.DispName))
            sb.Append("  ·  ").Append(r.DispName);
        // 只有同型号有两台以上时才把车牌亮出来，平时不占地方
        if (DupModel(r.Model)) sb.Append("  ·  ").Append(r.Plate);
        if (r.Cust1 || r.Cust2) sb.Append("  ·  自定义漆");
        if (!string.IsNullOrEmpty(r.Time)) sb.Append("  ·  ").Append(r.Time);
        return sb.ToString();
    }

    // 库里同型号是否不止一台（决定要不要显示车牌来区分）
    private bool DupModel(int model)
    {
        int n = 0;
        foreach (CarRec r in cars)
            if (r.Model == model && ++n > 1) return true;
        return false;
    }

    // 车辆大类
    private static string GroupOf(int cls)
    {
        if (cls == 8 || cls == 13) return "摩托 / 两轮";
        if (cls == 15 || cls == 16) return "飞行器";
        if (cls == 14) return "船艇";
        return "汽车";
    }

    // 最近使用排最前。手写稳定插入排序：Lu 相同的（尤其是全为 0 的老记录）
    // 保持文件里原来的顺序，不会因为 List.Sort 不稳定而每次打开都乱跳
    private static void SortByRecent(List<CarRec> list)
    {
        for (int i = 1; i < list.Count; i++)
        {
            CarRec cur = list[i];
            int j = i - 1;
            while (j >= 0 && list[j].Lu < cur.Lu) { list[j + 1] = list[j]; j--; }
            list[j + 1] = cur;
        }
    }

    // 用过一次就刷新时间戳并落盘：叫车、存车都算"用"
    private void Touch(CarRec r)
    {
        if (r == null) return;
        r.Lu = DateTimeOffset.Now.ToUnixTimeSeconds();
        SaveCars();
    }

    private List<CarRec> Ordered()
    {
        List<CarRec> list = new List<CarRec>();
        string[] groups = { "汽车", "摩托 / 两轮", "飞行器", "船艇" };
        foreach (string g in groups)
        {
            List<CarRec> part = new List<CarRec>();
            foreach (CarRec r in cars)
                if (GroupOf(r.Cls) == g) part.Add(r);
            SortByRecent(part);          // 每个大类内部：最近使用 → 最久没用
            list.AddRange(part);
        }
        List<CarRec> rest = new List<CarRec>();
        foreach (CarRec r in cars) if (!list.Contains(r)) rest.Add(r);
        SortByRecent(rest);
        list.AddRange(rest);
        return list;
    }

    private static string KeyOf(int model, string plate) { return model + "|" + plate; }

    // 这台车现在是否已经在世界里
    private bool OnRoad(CarRec r)
    {
        int h;
        string k = KeyOf(r.Model, r.Plate);
        if (!active.TryGetValue(k, out h)) return false;
        if (Function.Call<bool>(Hash.DOES_ENTITY_EXIST, h)) return true;
        active.Remove(k);
        return false;
    }

    // ---------------- 输入/循环 ----------------
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.KeyCode == Keys.F6) { ToggleMenu(); return; }
            if (e.KeyCode == Keys.F7) { ToggleSpawn(); return; }
        }
        catch (Exception ex) { Log("key: " + ex.Message); }
    }

    // ---------------- 刷车器菜单（F7 独立一页） ----------------
    private void ToggleSpawn()
    {
        try
        {
            if (spawnMenu == null) BuildSpawnMenu();
            if (spawnMenu == null) return;

            if (spawnMenu.Visible)
            {
                CloseSpawnMenu();
                Log("spawner closed");
                return;
            }

            // 两个菜单不叠在一起：开刷车器就把车库菜单收掉
            if (mainMenu != null && mainMenu.Visible)
            {
                mainMenu.Visible = false;
                menuWanted = false;
                view = 0;
                holdIdx = -1;
            }

            spawnConfirm = false;
            spawnPick = null;
            clipPickMode = false;
            clipCandidates.Clear();
            HidePreview();
            // 顺手探一眼剪贴板：副标题直接显示现在能刷哪台（复制了好几台就显示"N 台"）
            clipModels = ParseClipModels(ReadClipboardText());
            clipPeek = ClipSummary(clipModels);
            BuildSpawnMenu();
            spawnMenu.Visible = true;
            spawnWanted = true;
            spawnMenu.SelectedIndex = 0;
            navLockUntil = Game.GameTime + 250;   // 开菜单那一下别被当成方向输入
            Log("spawner opened, catalog=" + catalog.Count);
        }
        catch (Exception ex) { Log("toggle spawn: " + ex.Message); }
    }

    private void BuildSpawnMenu()
    {
        try
        {
            if (spawnMenu == null)
            {
                spawnMenu = new NativeMenu("刷车器", "复制车串 · 粘贴刷车");
                spawnPool.Add(spawnMenu);
            }
            else spawnMenu.Clear();

            // 确认页：先让你看见这台车，再决定买不买
            if (spawnConfirm && spawnPick != null) { BuildSpawnConfirm(); return; }

            // 剪贴板里好几台：先选一台
            if (clipPickMode && clipCandidates.Count > 0) { BuildClipPick(); return; }

            NativeItem clip = new NativeItem("从剪贴板刷车（" + Cash(feeSpawn) + "）",
                clipPeek.Length == 0 ? "剪贴板里没有车串：网页图鉴里点「复制刷车串」再来"
                                     : clipPeek);
            clip.Activated += delegate { SpawnFromClipboard(); };
            spawnMenu.Add(clip);

            if (spawnRecent.Count > 0)
            {
                spawnMenu.Add(new NativeSeparatorItem());
                NativeItem h = new NativeItem("再刷一次（本次游戏刷过的）", "不用再复制，直接点");
                h.Enabled = false;
                spawnMenu.Add(h);
                for (int i = 0; i < spawnRecent.Count && i < 6; i++)
                {
                    CatCar rc = LookupModel(spawnRecent[i]);
                    NativeItem it = new NativeItem(CatName(rc), rc.CatCn + " · 模型 " + rc.Model);
                    it.Activated += delegate { clipPickMode = false; AskSpawn(rc); };
                    spawnMenu.Add(it);
                }
            }

            spawnMenu.Add(new NativeSeparatorItem());

            NativeItem close = new NativeItem("关闭（F7）", D0);
            close.Activated += delegate { CloseSpawnMenu(); };
            spawnMenu.Add(close);
        }
        catch (Exception ex) { Log("build spawn menu: " + ex.Message); }
    }

    // 剪贴板里一次有好几台：列出来挑一台（每行都带中文名和分类，选完还是进确认页）
    private void BuildClipPick()
    {
        NativeItem head = new NativeItem("剪贴板里有 " + clipCandidates.Count + " 台车", "选一台继续，Esc 退出");
        head.Enabled = false;
        spawnMenu.Add(head);
        spawnMenu.Add(new NativeSeparatorItem());

        foreach (CatCar c0 in clipCandidates)
        {
            CatCar cc = c0;
            NativeItem it = new NativeItem(CatName(cc), "carshare:" + cc.Model + " · " + cc.CatCn);
            it.Activated += delegate { clipPickMode = false; AskSpawn(cc); };
            spawnMenu.Add(it);
        }

        spawnMenu.Add(new NativeSeparatorItem());
        NativeItem back = new NativeItem("← 返回", D0);
        back.Activated += delegate { clipPickMode = false; BuildSpawnMenu(); };
        spawnMenu.Add(back);

        spawnMenu.SelectedIndex = 2;   // 跳过标题和分隔线，直接落在第一台
    }

    private void CloseSpawnMenu()
    {
        if (spawnMenu != null) spawnMenu.Visible = false;
        spawnWanted = false;
        spawnConfirm = false;
        spawnPick = null;
        clipPickMode = false;
        clipCandidates.Clear();
        HidePreview();
    }

    // 点了结果列表里的车：先进确认页，同时在身侧摆出实体模型给你看
    private void AskSpawn(CatCar c)
    {
        try
        {
            spawnPick = c;
            spawnConfirm = true;
            spawnMenu.Clear();          // 免得确认页出现时上一帧的搜索列表还挂在下面
            BuildSpawnMenu();

            CarRec tmp = new CarRec();
            tmp.Model = ModelHash(c.Model);
            tmp.Plate = "";
            tmp.DispName = CatName(c);
            try { tmp.Cls = Function.Call<int>(Hash.GET_VEHICLE_CLASS_FROM_NAME, tmp.Model); }
            catch { tmp.Cls = 0; }
            ShowPreview(tmp, true);     // force：就算关掉了「车辆预览」，确认页也要给看实体
            navLockUntil = Game.GameTime + 200;
        }
        catch (Exception ex) { Log("ask spawn: " + ex.Message); }
    }

    // 关掉确认页（不花钱）；如果是从「剪贴板里有 N 台」进来的，退回那一页继续挑
    private void CancelSpawnAsk()
    {
        spawnConfirm = false;
        spawnPick = null;
        HidePreview();
        clipPickMode = clipCandidates.Count > 1;
        BuildSpawnMenu();
        navLockUntil = Game.GameTime + 200;
    }

    private void BuildSpawnConfirm()
    {
        CatCar c = spawnPick;
        int money = MyMoney();
        bool affordable = (money < 0) || (money >= feeSpawn);

        NativeItem head = new NativeItem("确认刷出这台？", "回车=买下并刷到面前　Esc=取消");
        head.Enabled = false;
        spawnMenu.Add(head);
        spawnMenu.Add(new NativeSeparatorItem());

        NativeItem name = new NativeItem("车型：" + CatName(c), "英文名 " + c.Label + " · 分类 " + c.CatCn + "　目录价 " + Cash(c.Price));
        name.Enabled = false;
        spawnMenu.Add(name);

        NativeItem mdl = new NativeItem("模型：" + c.Model, "刷出来就是这台，模型名可复制到别处用");
        mdl.Enabled = false;
        spawnMenu.Add(mdl);

        NativeItem cost = new NativeItem("刷车费：" + Cash(feeSpawn),
            affordable ? "付款后余额约 " + Cash(Math.Max(0, money - feeSpawn)) : "~r~现金不够：现在只有 " + Cash(Math.Max(0, money)));
        cost.Enabled = false;
        spawnMenu.Add(cost);
        spawnMenu.Add(new NativeSeparatorItem());

        NativeItem ok = new NativeItem("✓ 确认刷出（" + Cash(feeSpawn) + "）", affordable ? "从现金里扣，扣完把车刷到你面前" : "现金不足，先把钱攒够");
        ok.Enabled = affordable;
        ok.Activated += delegate { SpawnCatalog(spawnPick); };
        spawnMenu.Add(ok);

        NativeItem no = new NativeItem("✗ 取消（Esc）", "不花钱");
        no.Activated += delegate { CancelSpawnAsk(); };
        spawnMenu.Add(no);

        NativeItem back = new NativeItem("← 返回", D0);
        back.Activated += delegate { CancelSpawnAsk(); };
        spawnMenu.Add(back);

        spawnMenu.SelectedIndex = spawnMenu.Items.Count - 3;   // 光标默认停在「确认刷出」上
    }

    private void ToggleMenu()
    {
        if (mainMenu == null) return;
        if (!mainMenu.Visible)
        {
            // 车库菜单打开前先把刷车器收掉，避免两页叠着
            if (spawnMenu != null && spawnMenu.Visible) CloseSpawnMenu();
            view = 0;
            holdIdx = -1;
            BuildMenus();
            mainMenu.Visible = true;
            menuWanted = true;
            mainMenu.SelectedIndex = 0;
            // 开菜单的这次按键本身就是方向键（十字键上），不锁一下会被 LemonUI 当成"往上翻"，直接跳到最底下
            navLockUntil = Game.GameTime + 250;
        }
        else
        {
            mainMenu.Visible = false;
            menuWanted = false;
            view = 0;
            holdIdx = -1;
        }
    }

    // ---------------- 手柄 ----------------
    private int ReadPadButtons()
    {
        if (padApiDead) return 0;
        try
        {
            for (uint i = 0; i < 4; i++)
            {
                XPadState st;
                if (XInputGetState(i, out st) == 0) return st.Buttons;
            }
            return 0;
        }
        catch (Exception ex)
        {
            padApiDead = true;
            Log("xinput 不可用，手柄触发自动关闭：" + ex.Message);
            return 0;
        }
    }

    private void HandleGamepad()
    {
        if (!padOn || padApiDead) return;
        try
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists() || Game.IsPaused) { prevPadBtn = 0; return; }

            bool menuOpen = mainMenu != null && mainMenu.Visible;
            int btn = ReadPadButtons();
            bool keyDown = (btn & padKeyMask) != 0;
            bool wasDown = (prevPadBtn & padKeyMask) != 0;
            bool bDown = (btn & 0x2000) != 0;          // B 键（XInput 原始位，不受游戏内语境影响）
            bool bWasDown = (prevPadBtn & 0x2000) != 0;
            prevPadBtn = btn;

            // 菜单开着时 B = 返回上一级
            if (menuOpen && bDown && !bWasDown && Game.GameTime >= navLockUntil) GoBack();

            bool modDown;
            if (padModMask == 0)
            {
                // 纯十字键模式：XInput 读不到时退回游戏自带的电话键（十字键上）
                modDown = true;
                if (!keyDown)
                {
                    keyDown = Game.IsControlJustPressed(GTA.Control.PhoneUp);
                    wasDown = false;
                }
            }
            else modDown = (btn & padModMask) != 0;

            // 组合键按住期间压掉原版十字键 / 肩键，避免同时弹出电话、角色轮盘、切电台
            if (modDown || menuOpen)
            {
                Game.DisableControlThisFrame(GTA.Control.Phone);
                Game.DisableControlThisFrame(GTA.Control.PhoneUp);
                Game.DisableControlThisFrame(GTA.Control.PhoneDown);
                Game.DisableControlThisFrame(GTA.Control.PhoneLeft);
                Game.DisableControlThisFrame(GTA.Control.PhoneRight);
                Game.DisableControlThisFrame(GTA.Control.PhoneSelect);
                Game.DisableControlThisFrame(GTA.Control.CharacterWheel);
            }
            if (modDown)
            {
                // RB 在车上原本是切电台，在地上是掩体/特殊能力，按住期间一并压掉
                Game.DisableControlThisFrame(GTA.Control.VehicleNextRadio);
                Game.DisableControlThisFrame(GTA.Control.VehiclePrevRadio);
                Game.DisableControlThisFrame(GTA.Control.VehicleNextRadioTrack);
                Game.DisableControlThisFrame(GTA.Control.VehiclePrevRadioTrack);
                Game.DisableControlThisFrame(GTA.Control.VehicleRadioWheel);
                Game.DisableControlThisFrame(GTA.Control.Cover);
                Game.DisableControlThisFrame(GTA.Control.SpecialAbility);
            }

            if (modDown && keyDown && !wasDown)
            {
                if (!padLogged) { padLogged = true; Log("手柄触发已生效：mod=" + padModMask + " key=" + padKeyMask); }
                ToggleMenu();
            }
        }
        catch (Exception ex) { Log("pad: " + ex.Message); }
    }

    // 手柄 B / 鼠标右键 = 返回上一级；已经在主菜单就关掉菜单
    private void GoBack()
    {
        if (mainMenu == null) { view = 0; return; }
        if (Game.GameTime < navLockUntil)
        {
            // 刚切过页，这一下不重复处理，但绝不能让它把菜单关掉
            if (view != 0) mainMenu.Visible = true;
            return;
        }
        if (view == 0)
        {
            mainMenu.Visible = false;
            menuWanted = false;
            holdIdx = -1;
            return;
        }

        int next;
        switch (view)
        {
            case 18: next = 7; holdIdx = 7; break;      // 回「防护」那一行
            case 16: next = 15; holdIdx = colorGroup; break;
            case 15: next = 14; holdIdx = colorTarget; break;
            case 14: next = 7; holdIdx = 8; break;      // 回「飞机涂装 / 颜色」那一行
            case 13: next = slotBackView; holdIdx = slotBackView == 14 ? 0 : slotRow; break;
            case 12: next = 7; holdIdx = 4; break;      // 回到「外观改装」那一行
            case 11: next = 9; holdIdx = showTarget; break;
            case 10: next = 9; holdIdx = 0; break;
            case 9: next = 7; holdIdx = 9; break;       // 回到「车辆展示」
            case 6: next = 7; pendingDestroy = null; holdIdx = 10; break;   // 回「删除本车」行
            case 5: next = 4; holdIdx = 0; break;
            default: next = 0; holdIdx = 1; break;      // 回主菜单停在「当前车辆」那行
        }
        view = next;
        pendingRebuild = true;
        mainMenu.Visible = true;                        // 别让游戏顺手把菜单关掉
        navLockUntil = Game.GameTime + 200;
    }

    // 性能件是否已经全在最高档（引擎 / 刹车 / 变速箱 / 涡轮 / 装甲）
    // 车本身没有该槽位、或只有原厂一档的，算作已满，不算欠改
    private static bool IsAllMaxed(Vehicle v)
    {
        try
        {
            if (v == null || !v.Exists()) return false;
            EnsureKit(v);
            VehicleModCollection m = v.Mods;
            foreach (VehicleModType t in PerfSlots)
            {
                if ((int)t == 18)
                {
                    int tc = TurboCount(v);
                    if (tc <= 0) continue;                 // 没涡轮槽＝不欠改
                    if (TurboIndex(v) != tc - 1) return false;
                    continue;
                }
                try
                {
                    if (!m.Contains(t)) continue;
                    int last = m[t].Count - 1;
                    if (last <= 0) continue;
                    if (m[t].Index != last) return false;
                }
                catch { return false; }
            }
            return true;
        }
        catch { return false; }
    }

    // 性能件一键满级：引擎 / 刹车 / 变速箱 / 涡轮 / 装甲（防御）直接顶到最高档，不用用户一档一档点
    private void MaxOutPerformance(Vehicle v)
    {
        try
        {
            if (v == null || !v.Exists()) return;
            if (IsAllMaxed(v)) return;                      // 已经全是最高档，没必要再动一遍
            VehicleModCollection m = v.Mods;
            // 注意：这里不装套件。SET_VEHICLE_MOD_KIT 会把车上已有的改装件重置，
            // 在"改完一件顺手顶性能件"这种场景里调用会把刚改的那件抹掉
            foreach (VehicleModType t in PerfSlots)
            {
                if ((int)t == 18)
                {
                    int tc = TurboCount(v);
                    if (tc > 0 && TurboIndex(v) != tc - 1) SetTurbo(v, tc - 1);
                    continue;
                }
                try
                {
                    if (!m.Contains(t)) continue;
                    int last = m[t].Count - 1;
                    if (last >= 0 && m[t].Index != last) m[t].Index = last;
                }
                catch { }
            }
        }
        catch (Exception ex) { Log("maxout: " + ex.Message); }
    }

    // 手动一键性能满改：引擎 / 刹车 / 变速箱 / 装甲 全顶最高档，并把外观件原样保回来
    private void MaxPerfManual()
    {
        try
        {
            Ped p = Game.Player.Character;
            Vehicle v = (p != null && p.IsInVehicle()) ? p.CurrentVehicle : DeployedVehicle();
            if (v == null) { Notify("~y~现在没有可满改的车"); return; }
            if (IsAllMaxed(v))
            {
                // 已经是全满的车再点一次只会白扣一笔钱，这里直接劝退
                Notify("~y~这台车已经满改了~s~（引擎 / 刹车 / 变速箱 / 涡轮 / 装甲都在最高档），不用再花钱");
                return;
            }
            if (!CanPay(feeMaxPerf, "一键满改")) return;
            VehicleModCollection m = v.Mods;

            // 先记住当前外观件：装套件那一下会把这些重置，最后要写回去
            CarRec keep = Capture(v, true);
            try { m.InstallModKit(); } catch { }

            StringBuilder sb = new StringBuilder();
            foreach (VehicleModType t in PerfSlots)
            {
                if ((int)t == 18)
                {
                    int tc = TurboCount(v);
                    if (tc <= 0) { sb.Append(ModName(t) + "无 "); continue; }
                    if (TurboIndex(v) != tc - 1) SetTurbo(v, tc - 1);
                    sb.Append(ModName(t) + " " + (TurboIndex(v) + 1) + "/" + tc + "  ");
                    continue;
                }
                try
                {
                    if (!m.Contains(t)) { sb.Append(ModName(t) + "无 "); continue; }
                    int last = m[t].Count - 1;
                    if (last < 0) { sb.Append(ModName(t) + "无 "); continue; }
                    if (m[t].Index != last) m[t].Index = last;
                    sb.Append(ModName(t) + " " + (m[t].Index + 1) + "/" + (last + 1) + "  ");
                }
                catch { sb.Append(ModName(t) + "失败 "); }
            }

            // 外观件写回去（涡轮属于性能件，跳过，否则刚顶满的涡轮会被开机时的原厂值覆盖）
            foreach (VehicleModType t in ModOrder)
            {
                if ((int)t == 18) continue;
                int ix = keep.ModIdx[(int)t];
                if (ix < 0) continue;
                try { if (m.Contains(t)) m[t].Index = ix; } catch { }
            }
            // 涂装也要保回来：飞机满改时套件会把 48 号槽刷掉
            try { if (keep.Livery >= 0 && m.Contains(VehicleModType.Livery)) m.Livery = keep.Livery; } catch { }

            bool saved = SaveAfterMod(v);
            Pay(feeMaxPerf, "一键满改");
            Notify("~g~满改：" + sb.ToString().Trim() + (saved ? "" : "（未入库）"));
            Log("manual maxperf " + sb.ToString() + " saved=" + saved);
            pendingRebuild = true;
        }
        catch (Exception ex) { Notify("~r~满改失败：" + ex.Message); Log("maxperf error: " + ex); }
    }

    // 氮气开关：本质是把涡轮槽在原厂 / 最高档之间来回切（CarNitro 认得"有没有涡轮"）
    private void ToggleNitro(Vehicle v)
    {
        try
        {
            if (v == null || !v.Exists()) { Notify("~y~现在没有可操作的车"); return; }
            bool on = TurboOn(v);
            if (on)
            {
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, v, 18);
                if (TurboOn(v)) Function.Call(Hash.SET_VEHICLE_MOD, v, 18, -1, false);
                if (TurboOn(v)) { Notify("~r~涡轮卸不下来（" + SlotProbe(v) + "）"); Log("nitro off failed " + SlotProbe(v)); return; }
            }
            else if (!ForceTurboOn(v))
            {
                Notify("~r~这台车游戏里不让装涡轮（" + SlotProbe(v) + "）");
                Log("nitro on failed " + SlotProbe(v));
                return;
            }
            bool saved = SaveAfterMod(v);
            Notify(on ? "~y~氮气 关~s~（涡轮退回原厂）" + (saved ? "" : "（未入库）")
                      : "~g~氮气 开~s~（涡轮已装，按住加速键试试）" + (saved ? "" : "（未入库）"));
            Log("nitro toggle -> " + (!on) + " saved=" + saved);
            pendingRebuild = true;
        }
        catch (Exception ex) { Notify("~r~氮气开关失败：" + ex.Message); Log("nitro: " + ex); }
    }

    // ---------------- 防护（防爆 / 防弹） ----------------
    private static string PfName(int lvl)
    {
        if (lvl >= 2) return "防爆 + 防弹";
        if (lvl == 1) return "防爆";
        return "关";
    }

    // 实体保护：0=全关；1=防爆（含防火）；2=防爆 + 防弹
    // 注意 SET_ENTITY_PROOFS 不随车保存，换车/重建实体就没了，所以必须按记录重新补
    private void ApplyProofs(Vehicle v, int lvl)
    {
        try
        {
            if (v == null || !v.Exists()) return;
            bool bullet = lvl >= 2;
            bool boom = lvl >= 1;
            Function.Call(Hash.SET_ENTITY_PROOFS, v, bullet, boom, boom, false, false, false, false, false);
        }
        catch (Exception ex) { Log("proofs: " + ex.Message); }
    }

    // 菜单里手动切防护档：只作用在这台实体上，不写存档、叫车也不恢复
    private void SetProofLevel(Vehicle v, int lvl)
    {
        try
        {
            if (v == null || !v.Exists()) { Notify("~y~现在没有可操作的车"); return; }
            ApplyProofs(v, lvl);
            Notify("~g~防护：" + PfName(lvl) + "（只对这台有效，收车就没了）");
            Log("proof level=" + lvl + " (不落库)");
        }
        catch (Exception ex) { Notify("~r~设置失败：" + ex.Message); Log("proof set: " + ex); }
        pendingRebuild = true;
    }

    // ---------------- 飞机配色 ----------------
    private class PaintGroup
    {
        public string Name;
        public string[] Names;
        public VehicleColor[] Colors;
        public PaintGroup(string n, string[] names, VehicleColor[] colors) { Name = n; Names = names; Colors = colors; }
    }

    private static readonly PaintGroup[] PaintGroups = new PaintGroup[]
    {
        new PaintGroup("黑 / 深灰", new string[] { "金属黑", "石墨黑", "黑钢", "枪灰", "无烟煤灰", "哑光黑", "旧黑", "纯黑" },
            new VehicleColor[] { VehicleColor.MetallicBlack, VehicleColor.MetallicGraphiteBlack, VehicleColor.MetallicBlackSteel,
                VehicleColor.MetallicGunMetal, VehicleColor.MetallicAnthraciteGray, VehicleColor.MatteBlack,
                VehicleColor.WornBlack, VehicleColor.UtilBlack }),

        new PaintGroup("银 / 白", new string[] { "金属银", "蓝银", "钢灰", "影银", "石银", "金属白", "纯白", "拉丝铝" },
            new VehicleColor[] { VehicleColor.MetallicSilver, VehicleColor.MetallicBlueSilver, VehicleColor.MetallicSteelGray,
                VehicleColor.MetallicShadowSilver, VehicleColor.MetallicStoneSilver, VehicleColor.MetallicWhite,
                VehicleColor.PureWhite, VehicleColor.BrushedAluminium }),

        new PaintGroup("红", new string[] { "金属红", "都灵红", "法拉利红", "烈焰红", "优雅红", "石榴红", "赤霞珠红", "糖果红" },
            new VehicleColor[] { VehicleColor.MetallicRed, VehicleColor.MetallicTorinoRed, VehicleColor.MetallicFormulaRed,
                VehicleColor.MetallicBlazeRed, VehicleColor.MetallicGracefulRed, VehicleColor.MetallicGarnetRed,
                VehicleColor.MetallicCabernetRed, VehicleColor.MetallicCandyRed }),

        new PaintGroup("橙 / 棕", new string[] { "金属橙", "日出橙", "古典金", "巧克力棕", "金棕", "浅棕", "苔藓棕", "榉木" },
            new VehicleColor[] { VehicleColor.MetallicOrange, VehicleColor.MetallicSunriseOrange, VehicleColor.MetallicClassicGold,
                VehicleColor.MetallicChocoBrown, VehicleColor.MetallicGoldenBrown, VehicleColor.MetallicLightBrown,
                VehicleColor.MetallicMossBrown, VehicleColor.MetallicBeechwood }),

        new PaintGroup("黄", new string[] { "出租车黄", "竞速黄", "黄鸟", "柠檬黄", "香槟", "旧出租车黄" },
            new VehicleColor[] { VehicleColor.MetallicTaxiYellow, VehicleColor.MetallicRaceYellow, VehicleColor.MetallicYellowBird,
                VehicleColor.MetallicLime, VehicleColor.MetallicChampagne, VehicleColor.WornTaxiYellow }),

        new PaintGroup("绿", new string[] { "深绿", "竞速绿", "海绿", "橄榄绿", "金属绿", "汽油蓝绿", "哑光柠檬绿", "哑光森林绿" },
            new VehicleColor[] { VehicleColor.MetallicDarkGreen, VehicleColor.MetallicRacingGreen, VehicleColor.MetallicSeaGreen,
                VehicleColor.MetallicOliveGreen, VehicleColor.MetallicGreen, VehicleColor.MetallicGasolineBlueGreen,
                VehicleColor.MatteLimeGreen, VehicleColor.MatteForestGreen }),

        new PaintGroup("蓝", new string[] { "午夜蓝", "深蓝", "萨克森蓝", "金属蓝", "水手蓝", "港湾蓝", "钻石蓝", "冲浪蓝", "航海蓝", "极蓝" },
            new VehicleColor[] { VehicleColor.MetallicMidnightBlue, VehicleColor.MetallicDarkBlue, VehicleColor.MetallicSaxonyBlue,
                VehicleColor.MetallicBlue, VehicleColor.MetallicMarinerBlue, VehicleColor.MetallicHarborBlue,
                VehicleColor.MetallicDiamondBlue, VehicleColor.MetallicSurfBlue, VehicleColor.MetallicNauticalBlue,
                VehicleColor.MetallicUltraBlue }),

        new PaintGroup("紫 / 粉", new string[] { "金属紫", "黑紫", "紫蓝", "哑光紫", "亮粉", "朱砂粉" },
            new VehicleColor[] { VehicleColor.MetallicPurple, VehicleColor.MetallicBlackPurple, VehicleColor.MetallicPurpleBlue,
                VehicleColor.MattePurple, VehicleColor.HotPink, VehicleColor.MetallicVermillionPink }),

        new PaintGroup("特殊", new string[] { "镀铬", "拉丝钢", "拉丝黑钢", "纯金", "哑光白", "埃普西隆蓝" },
            new VehicleColor[] { VehicleColor.Chrome, VehicleColor.BrushedSteel, VehicleColor.BrushedBlackSteel,
                VehicleColor.PureGold, VehicleColor.MatteWhite, VehicleColor.EpsilonBlue }),
    };

    private static string PaintName(int idx)
    {
        foreach (PaintGroup g in PaintGroups)
            for (int i = 0; i < g.Colors.Length; i++)
                if ((int)g.Colors[i] == idx) return g.Names[i];
        return "颜色 " + idx;
    }

    private void ApplyPaletteColor(Vehicle v, int target, VehicleColor c)
    {
        try
        {
            if (v == null || !v.Exists()) { Notify("~y~现在没有可操作的飞机"); return; }
            if (!CanPay(feePaint, "飞机涂装 / 颜色")) return;
            VehicleModCollection m = v.Mods;
            if (target == 2) m.SecondaryColor = c;
            else if (target == 3) m.PearlescentColor = c;
            else m.PrimaryColor = c;

            bool saved = SaveAfterMod(v);
            Pay(feePaint, "飞机涂装 / 颜色");
            Notify("~g~" + (target == 1 ? "主色" : target == 2 ? "副色" : "珠光") + "：" + PaintName((int)c)
                + (saved ? "" : "（未入库）"));
            Log("paint target=" + target + " color=" + (int)c + " saved=" + saved);
        }
        catch (Exception ex) { Notify("~r~换色失败：" + ex.Message); Log("paint: " + ex); }
        pendingRebuild = true;
    }

    // 改装槽的中文名
    private static readonly VehicleModType[] ModOrder = new VehicleModType[]
    {
        // 改装菜单留外观件：悬挂、前/后保险杠、尾翼、中网、车顶、排气、引擎盖，外加涡轮
        // 引擎 / 刹车 / 变速箱 / 装甲 属于性能件，入库和叫车时自动满级，不再列出来让用户点
        // 涡轮(18) 列在这里是为了当开关用：装了涡轮才有氮气（见 CarNitro.ini 的 RequireTurbo）
        VehicleModType.Suspension, VehicleModType.FrontBumper, VehicleModType.RearBumper, VehicleModType.Spoilers,
        VehicleModType.Grille, VehicleModType.Roof, VehicleModType.Exhaust, VehicleModType.Hood,
        (VehicleModType)18
    };

    // 性能件槽位：引擎 / 刹车 / 变速箱 / 涡轮 / 装甲（Turbo 在 SHVDN3 的枚举里没有成员，只能强转 18）
    private static readonly VehicleModType[] PerfSlots = new VehicleModType[]
    {
        VehicleModType.Engine, VehicleModType.Brakes, VehicleModType.Transmission, (VehicleModType)18, VehicleModType.Armor
    };

    // 涡轮槽(18)必须直接问原生：SHVDN3 的 VehicleModCollection 对枚举里没定义的槽位
    // 会走 Contains 返回 false / 索引器抛异常，表现出来就是"这车有涡轮槽却报没有"
    // 车库刷出来的车没装改装套件（mod kit），这时原生 GET_NUM_VEHICLE_MODS 对所有槽位
    // 一律回 0，表现出来就是"这车明明有涡轮槽，却报没有 / 改装页一片空"。
    // 先按原样问，问不出来就补套件（补完把已装的件按原值全写回，不动外观），再问一次。
    private static bool HasKit(Vehicle v)
    {
        try { return Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v, 11) > 0; } catch { return false; }
    }

    private static void EnsureKit(Vehicle v)
    {
        try
        {
            if (v == null || !v.Exists() || HasKit(v)) return;
            int[] snap = new int[50];
            for (int i = 0; i < 50; i++)
            {
                try { snap[i] = Function.Call<int>(Hash.GET_VEHICLE_MOD, v, i); }
                catch { snap[i] = -1; }
            }
            Function.Call(Hash.SET_VEHICLE_MOD_KIT, v, 0);
            for (int i = 0; i < 50; i++)
                if (snap[i] >= 0) { try { Function.Call(Hash.SET_VEHICLE_MOD, v, i, snap[i], false); } catch { } }
        }
        catch { }
    }

    // 槽位档位数，0 = 这台车没这个槽
    private static int SlotCount(Vehicle v, int type)
    {
        try
        {
            int n = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v, type);
            if (n > 0) return n;
            EnsureKit(v);
            n = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v, type);
            return n > 0 ? n : 0;
        }
        catch { return 0; }
    }

    private static int SlotIndex(Vehicle v, int type)
    {
        try { return Function.Call<int>(Hash.GET_VEHICLE_MOD, v, type); } catch { return -1; }
    }

    // 涡轮(18) 是开关型(toggle)改装件：GET_NUM_VEHICLE_MODS 对它永远回 0，
    // GET_VEHICLE_MOD 也永远回 -1（装了也是 -1），这两个都读不出来。
    // 开关型件唯一正确的读法是 IS_TOGGLE_MOD_ON，装/卸用 TOGGLE_VEHICLE_MOD。
    private static bool TurboOn(Vehicle v)
    {
        try { return Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, v, 18); } catch { return false; }
    }

    // 1 = 有这个槽（装得上），0 = 没这个槽
    private static int TurboCount(Vehicle v)
    {
        try
        {
            if (TurboOn(v)) return 1;
            Function.Call(Hash.TOGGLE_VEHICLE_MOD, v, 18);
            bool ok = TurboOn(v);
            if (ok) Function.Call(Hash.TOGGLE_VEHICLE_MOD, v, 18);   // 探完立刻还原
            return ok ? 1 : 0;
        }
        catch { return 0; }
    }

    // 统一成"装了 = 0，原厂 = -1"，外面那些档位逻辑就能照常跑
    private static int TurboIndex(Vehicle v) { return TurboOn(v) ? 0 : -1; }

    private static void SetTurbo(Vehicle v, int ix)
    {
        try
        {
            bool want = ix >= 0;
            if (want == TurboOn(v)) return;
            Function.Call(Hash.TOGGLE_VEHICLE_MOD, v, 18);
            if (want != TurboOn(v)) Function.Call(Hash.SET_VEHICLE_MOD, v, 18, want ? 0 : -1, false);
        }
        catch { }
    }

    // 保底：快照全部已装件 → 强装套件 → 按原值写回（外观不动）
    private static void ForceKit(Vehicle v)
    {
        try
        {
            int[] snap = new int[50];
            for (int i = 0; i < 50; i++)
            {
                try { snap[i] = Function.Call<int>(Hash.GET_VEHICLE_MOD, v, i); }
                catch { snap[i] = -1; }
            }
            Function.Call(Hash.SET_VEHICLE_MOD_KIT, v, 0);
            for (int i = 0; i < 50; i++)
                if (snap[i] >= 0) { try { Function.Call(Hash.SET_VEHICLE_MOD, v, i, snap[i], false); } catch { } }
        }
        catch { }
    }

    // 装涡轮：TOGGLE → 强装套件＋SET_VEHICLE_MOD → 再 TOGGLE，哪条通就用哪条
    private static bool ForceTurboOn(Vehicle v)
    {
        try
        {
            if (TurboOn(v)) return true;
            Function.Call(Hash.TOGGLE_VEHICLE_MOD, v, 18);
            if (TurboOn(v)) return true;
            ForceKit(v);
            Function.Call(Hash.SET_VEHICLE_MOD, v, 18, 0, false);
            if (TurboOn(v)) return true;
            Function.Call(Hash.TOGGLE_VEHICLE_MOD, v, 18);
            return TurboOn(v);
        }
        catch { return false; }
    }

    private static string SlotProbe(Vehicle v)
    {
        try
        {
            int n11 = -99, n18 = -99, k18 = -99;
            bool ton = false;
            try { ton = Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, v, 18); } catch { }
            try { n11 = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v, 11); } catch { }
            try { n18 = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, v, 18); } catch { }
            try { k18 = Function.Call<int>(Hash.GET_VEHICLE_MOD, v, 18); } catch { }
            return "引擎槽=" + n11 + " 涡轮槽=" + n18 + " 涡轮档=" + k18 + " 开关=" + ton;
        }
        catch { return "?"; }
    }

    private static string ModName(VehicleModType t)
    {
        switch (t)
        {
            case VehicleModType.Engine: return "引擎";
            case VehicleModType.Brakes: return "刹车";
            case VehicleModType.Transmission: return "变速箱";
            case VehicleModType.Suspension: return "悬挂";
            case VehicleModType.Armor: return "装甲";
            case VehicleModType.Spoilers: return "尾翼";
            case VehicleModType.FrontBumper: return "前保险杠";
            case VehicleModType.RearBumper: return "后保险杠";
            case VehicleModType.SideSkirt: return "侧裙";
            case VehicleModType.Exhaust: return "排气";
            case VehicleModType.Roof: return "车顶";
            case VehicleModType.Hood: return "引擎盖";
            case VehicleModType.Grille: return "中网";
            case (VehicleModType)18: return "涡轮";
            case VehicleModType.Frame: return "车架";
            case VehicleModType.Fender: return "左翼子板";
            case VehicleModType.RightFender: return "右翼子板";
            case VehicleModType.Ornaments: return "车头装饰";
            case VehicleModType.TrimDesign: return "内饰配色";
            case VehicleModType.Dashboard: return "仪表台";
            case VehicleModType.DialDesign: return "仪表盘";
            case VehicleModType.DoorSpeakers: return "车门喇叭";
            case VehicleModType.Seats: return "座椅";
            case VehicleModType.SteeringWheels: return "方向盘";
            case VehicleModType.ColumnShifterLevers: return "排挡杆";
            case VehicleModType.Plaques: return "铭牌";
            case VehicleModType.Speakers: return "音响";
            case VehicleModType.Trunk: return "后备箱内饰";
            case VehicleModType.Hydraulics: return "液压";
            case VehicleModType.EngineBlock: return "引擎内件";
            case VehicleModType.AirFilter: return "空滤";
            case VehicleModType.Struts: return "支撑杆";
            case VehicleModType.ArchCover: return "轮拱";
            case VehicleModType.Aerials: return "天线";
            case VehicleModType.Trim: return "饰条";
            case VehicleModType.Tank: return "油箱";
            case VehicleModType.Windows: return "车窗";
            case VehicleModType.PlateHolder: return "牌照架";
            case VehicleModType.VanityPlates: return "个性车牌";
            default: return t.ToString();
        }
    }

    // 直接写改装槽（不走改装店，所以不受剧情解锁限制）
    private void ApplyMod(Vehicle v, VehicleModType t, int idx)
    {
        try
        {
            VehicleModCollection m = v.Mods;
            bool isTurbo = (int)t == 18;
            int cnt = -1;
            if (isTurbo) cnt = TurboCount(v);
            else try { if (m.Contains(t)) cnt = m[t].Count; } catch { }
            int before = -99;
            if (isTurbo) before = TurboIndex(v);
            else try { if (m.Contains(t)) before = m[t].Index; } catch { }

            // 真的会变才收钱；点成当前这一档不收费
            int want = idx < 0 ? 0 : idx;
            bool willChange = isTurbo ? (want != before) : (idx != before);
            if (willChange && !CanPay(feeMod, "改装 " + ModName(t))) return;

            int back = -99;
            if (isTurbo)
            {
                if (cnt <= 1) { Notify("~y~这台车没有涡轮槽"); Log("apply 涡轮 no slot"); return; }
                SetTurbo(v, want);
                back = TurboIndex(v);
            }
            else if (idx < 0)
            {
                if (m.Contains(t)) m[t].Remove();
            }
            else
            {
                if (!m.Contains(t)) { Notify("~y~这台车没有这个改装槽"); Log("apply " + ModName(t) + " no slot"); return; }
                m[t].Index = idx;
                try { back = m[t].Index; } catch { }
                if (back != idx)
                {
                    m[t].Index = idx;
                    try { back = m[t].Index; } catch { }
                }
            }

            bool saved = SaveAfterMod(v);
            Log("apply " + ModName(t) + " want=" + idx + " got=" + back + " cnt=" + cnt + " before=" + before + " saved=" + saved);
            if (back != before) Pay(feeMod, "改装 " + ModName(t));
            // 装件本身不打提示（菜单里看得见）；只有"这台车还没入库、改了也存不下来"才提醒一次
            if (!saved) Notify("~y~这台车还没入库，记得点「保存本车」");
        }
        catch (Exception ex) { Notify("~r~改装失败：" + ex.Message); Log("mod: " + ex.Message); }
        pendingRebuild = true;
    }

    // 改完顺手写回车库记录（只在库里已有这台车时更新，不新建记录）
    private bool SaveAfterMod(Vehicle v)
    {
        try
        {
            CarRec r = Capture(v, true);
            int found = -1;
            for (int i = 0; i < cars.Count; i++)
            {
                if (cars[i].Model == r.Model && cars[i].Plate == r.Plate && r.Plate.Length > 0) { found = i; break; }
            }
            if (found < 0) return false;
            r.Owner = cars[found].Owner;
            r.Fav = cars[found].Fav;
            cars[found] = r;
            SaveCars();
            return true;
        }
        catch (Exception ex) { Log("save after mod: " + ex.Message); return false; }
    }

    private void OnTick(object sender, EventArgs e)
    {
        try
        {
            if (pendingRebuild) { pendingRebuild = false; sw.Restart(); BuildMenus(); sw.Stop(); if (sw.ElapsedMilliseconds >= 8) Log("slow build " + sw.ElapsedMilliseconds + "ms view=" + view + " cars=" + cars.Count); }

            // 改装持久化只在三个明确动作上做：菜单里手动装件、按「保存」、按「回收」。
            // 不在这里做任何上车/定时套用，避免无谓的每帧开销

            // 危险操作页不再有时间窗口：确认页会一直等你按，只有「确认删除 / 取消」两个出口

            HandleGamepad();
            // 刷车器只认剪贴板，不再抓键盘字母

            // 鼠标右键 = 返回上一级（右键不会让 LemonUI 关菜单，所以自己判）
            if (mainMenu != null && mainMenu.Visible)
            {
                Game.DisableControlThisFrame(GTA.Control.Aim);
                Game.DisableControlThisFrame(GTA.Control.FrontendPauseAlternate);
                if (Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, (int)GTA.Control.Aim)) GoBack();
            }
            menuWasVisible = mainMenu != null && mainMenu.Visible;

            

            // 自定义车漆下一帧再补一次，防止被套件/修复刷掉
            if (pendingPaint.Count > 0)
            {
                for (int i = pendingPaint.Count - 1; i >= 0; i--)
                {
                    PaintJob pj = pendingPaint[i];
                    if (pj != null && pj.V != null && pj.V.Exists()) ApplyColors(pj.V, pj.Rec);
                    pendingPaint.RemoveAt(i);
                }
            }

            if (previewVeh != null && (mainMenu == null || !mainMenu.Visible) && (spawnMenu == null || !spawnMenu.Visible)) HidePreview();

            if ((mainMenu != null && mainMenu.Visible) || (spawnMenu != null && spawnMenu.Visible))
            {
                Game.DisableControlThisFrame(GTA.Control.Phone);
                Game.DisableControlThisFrame(GTA.Control.PhoneUp);
                Game.DisableControlThisFrame(GTA.Control.PhoneDown);
                Game.DisableControlThisFrame(GTA.Control.PhoneLeft);
                Game.DisableControlThisFrame(GTA.Control.PhoneRight);
                Game.DisableControlThisFrame(GTA.Control.PhoneSelect);
                Game.DisableControlThisFrame(GTA.Control.PhoneCancel);
                Game.DisableControlThisFrame(GTA.Control.PhoneOption);
                Game.DisableControlThisFrame(GTA.Control.CharacterWheel);
            }
            if (Game.GameTime - lastBlipSync > 2000)
            {
                lastBlipSync = Game.GameTime;
                sw.Restart(); SyncBlips(); sw.Stop();
                if (sw.ElapsedMilliseconds >= 8) Log("slow blip " + sw.ElapsedMilliseconds + "ms");
            }

            if (pendingApply.Count > 0)
            {
                sw.Restart();
                for (int i = pendingApply.Count - 1; i >= 0; i--)
                {
                    PaintJob pj = pendingApply[i];
                    if (pj != null && pj.V != null && pj.V.Exists()) ReapplyAll(pj.V, pj.Rec);
                    pendingApply.RemoveAt(i);
                }
                sw.Stop();
                if (sw.ElapsedMilliseconds >= 8) Log("slow apply " + sw.ElapsedMilliseconds + "ms");
            }


            // 刚开菜单/刚切分类：这一小段时间里压掉方向输入，并把光标按在第一行
            if (spawnMenu != null && spawnMenu.Visible && Game.GameTime < navLockUntil)
            {
                Game.DisableControlThisFrame(GTA.Control.FrontendUp);
                Game.DisableControlThisFrame(GTA.Control.FrontendDown);
                Game.DisableControlThisFrame(GTA.Control.FrontendLeft);
                Game.DisableControlThisFrame(GTA.Control.FrontendRight);
                Game.DisableControlThisFrame(GTA.Control.PhoneUp);
                Game.DisableControlThisFrame(GTA.Control.PhoneDown);
                Game.DisableControlThisFrame(GTA.Control.PhoneLeft);
                Game.DisableControlThisFrame(GTA.Control.PhoneRight);
                if (spawnMenu.SelectedIndex != 0) spawnMenu.SelectedIndex = 0;
            }
            else if (mainMenu != null && mainMenu.Visible && Game.GameTime < navLockUntil)
            {
                Game.DisableControlThisFrame(GTA.Control.FrontendUp);
                Game.DisableControlThisFrame(GTA.Control.FrontendDown);
                Game.DisableControlThisFrame(GTA.Control.FrontendLeft);
                Game.DisableControlThisFrame(GTA.Control.FrontendRight);
                Game.DisableControlThisFrame(GTA.Control.PhoneUp);
                Game.DisableControlThisFrame(GTA.Control.PhoneDown);
                Game.DisableControlThisFrame(GTA.Control.PhoneLeft);
                Game.DisableControlThisFrame(GTA.Control.PhoneRight);
                int tgt = holdIdx >= 0 ? holdIdx : 0;
                if (tgt > mainMenu.Items.Count - 1) tgt = 0;
                if (mainMenu.SelectedIndex != tgt) mainMenu.SelectedIndex = tgt;
            }

            if (pool != null) pool.Process();
            if (spawnPool != null) spawnPool.Process();

            // 刷车器被 LemonUI / 游戏自己关掉（ESC、手柄 B）时同步状态
            if (spawnMenu != null && spawnWanted && !spawnMenu.Visible)
            {
                spawnWanted = false;
                // 被 ESC / 手柄 B 关掉时，确认页 / 多台选择页都算放弃，模型预览一并收回
                spawnConfirm = false;
                spawnPick = null;
                clipPickMode = false;
                HidePreview();
            }

            // LemonUI / 游戏自己可能会把菜单关掉（手柄 B、ESC）。子页面里一律当成"返回上一级"，
            // 只有主菜单（view 0）才允许真的关掉，这样就不会出现"按一下 B 直接退出整个 CarShare"
            if (mainMenu != null && menuWanted && !mainMenu.Visible)
            {
                if (view != 0) { GoBack(); }
                else { menuWanted = false; view = 0; holdIdx = -1; }
            }
        }
        catch (Exception ex) { Log("tick: " + ex.Message); }
    }


    // 把记录完整套到一台车身上（可重复调用，用于下一帧补救）
    private void ReapplyAll(Vehicle v, CarRec r)
    {
        try
        {
            VehicleModCollection m = v.Mods;

            // 1) 先装套件，再干别的（套件必须在改装之前）
            try { m.InstallModKit(); } catch { }
            m.WheelType = (VehicleWheelType)r.WheelType;

            // 2) 改装槽
            for (int i = 0; i < ModCount; i++)
            {
                if (r.ModIdx[i] < 0) continue;
                VehicleModType t = (VehicleModType)i;
                if (i == 18)
                {
                    if (TurboCount(v) > 0) SetTurbo(v, r.ModIdx[i]);
                    continue;
                }
                try
                {
                    if (!m.Contains(t)) continue;
                    VehicleMod mod = m[t];
                    mod.Index = r.ModIdx[i];
                    if (r.ModVar[i] == 1) mod.Variation = true;
                }
                catch { }
            }

            // 3) 开关类改装
            foreach (VehicleToggleModType tt in Enum.GetValues(typeof(VehicleToggleModType)))
            {
                bool on = (r.Toggles & (1 << (int)tt)) != 0;
                try { m[tt].IsInstalled = on; } catch { }
            }

            // 4) 车窗 / 涂装 / 胎烟 / 氖光 / 附加件
            m.WindowTint = (VehicleWindowTint)r.Tint;
            if (r.Livery >= 0) { try { m.Livery = r.Livery; } catch { } }
            m.TireSmokeColor = Color.FromArgb(r.SR, r.SG, r.SB);
            m.NeonLightsColor = Color.FromArgb(r.NR, r.NG, r.NB);
            m.SetNeonLightsOn(VehicleNeonLight.Left, r.NeonOn);
            m.SetNeonLightsOn(VehicleNeonLight.Right, r.NeonOn);
            m.SetNeonLightsOn(VehicleNeonLight.Front, r.NeonOn);
            m.SetNeonLightsOn(VehicleNeonLight.Back, r.NeonOn);

            for (int i = 0; i < 14; i++)
            {
                if ((r.ExtraOff & (1 << i)) != 0) Function.Call(Hash.SET_VEHICLE_EXTRA, v, i, true);
            }

            // 5) 车牌 / 车况
            if (!string.IsNullOrEmpty(r.Plate))
            {
                try
                {
                    m.LicensePlateStyle = (LicensePlateStyle)r.PlateStyle;
                    m.LicensePlate = r.Plate;
                }
                catch { }
            }
            // 车库出来的车一律是修好的：整车修复、不脏、油满
            Function.Call(Hash.SET_VEHICLE_FIXED, v);
            Function.Call(Hash.SET_VEHICLE_BODY_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_ENGINE_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_PETROL_TANK_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, v, 0.0f);
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, v, false);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, v, true, true, false);

            // 6) 颜色放最后写，避免被套件/修复刷掉
            ApplyColors(v, r);
        }
        catch (Exception ex) { Log("reapply: " + ex.Message); }
    }
}
