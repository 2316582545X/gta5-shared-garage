using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;

// ============================================================
//  共享车库 CarShare —— 三人共用，随时存车、随时叫车、随时还车
//  键盘 F6 / 手柄 LB + A：菜单（存车 / 叫车 / 归还 / 删除）
//  档名可在 scripts\CarShare\settings.txt 里改（pad / padmod / padkey）
// ============================================================
public class CarShare : Script
{
    private const int ModCount = 50;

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
    private bool pendingRebuild = false;
    private CarRec pendingDestroy = null;
    private int confirmUntil = 0;    // 危险操作页：确认删除的有效期（3 秒窗口）
    private int dangerUnlockAt = 0;  // 危险操作页：刚进去时的冷却，防连按
    private Vehicle previewVeh = null;
    private CarRec previewRec = null;
    private bool previewOn = true;
    private int view = 0;          // 0=主菜单 1=摩托 2=飞行器 3=船艇 4=品牌一览 5=某品牌的车 6=危险操作 7=当前车辆 8=收藏 9=展示 10=展示·部件
    private string brandFilter = "";  // view=5 时正在看的品牌
    private int navLockUntil = 0;  // 刚打开/切换视图时短暂锁住方向输入，避免开菜单就跳到最底下
    private bool menuWasVisible = false;             // 上一帧菜单是否开着（给 B / 右键返回用）
    private bool menuWanted = false;                 // 我们本意是不是要让菜单开着（区分"游戏偷偷关了"）
    // 展示页的开关状态只记在菜单里，不去读 native（Enhanced 上读引擎/车灯/敞篷状态会崩）
    private int showTarget = 0;      // 展示页的单项页：1=引擎 2=车灯 3=敞篷
    private int modSlot = 0;         // 改装页正在看的槽（VehicleModType 的整数值）
    private int holdIdx = -1;        // 重建菜单后光标要停在的行；-1 = 第 0 行
    private int slotRow = 0;         // 改装槽列表里，当前这一槽在第几行
    private int lastSeenVehHandle = 0;               // 上一帧坐着的车，用来在"刚上车"时把库里记录套回去
    private List<DelayedApply> delayed = new List<DelayedApply>();   // 叫车后延迟重套，防止 GTA 冲掉改装
    // 刚写完的改装件持续盯一段时间：GTA 有时会在几帧后把它刷回原值，发现不一致就再写
    private Vehicle fixV = null;
    private VehicleModType fixT = VehicleModType.Spoilers;
    private int fixIdx = -1;
    private int fixTries = 0;
    private int fixDue = 0;

    // ---------------- 手柄触发 ----------------
    // 十字键在原版全被占用（上=电话、下=角色轮盘、左右=电台），拿它当开关会连菜单导航一起顶掉；
    // Y 会触发原版"下车"，所以改用「LB + A」当开关，按住 LB 期间压掉原版电话/角色轮盘，松开即恢复。
    // 默认触发键：LB + A
    private bool padOn = true;
    private int padModMask = 0x0100;   // LB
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
        }
        catch (Exception ex) { Log("init: " + ex); }

        pool = new ObjectPool();
        BuildMenus();

        KeyDown += OnKeyDown;
        Tick += OnTick;
        Interval = 0;
        Log("CarShare 已加载，车辆数=" + cars.Count);
    }

    // ---------------- 设置 ----------------
    // 真名对照：由 AutoCatalog 的 site_catalog.json 生成，格式 哈希<TAB>真名
    private static readonly Dictionary<int, string> realNames = new Dictionary<int, string>();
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
            default: return 0x0100;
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
        return "LB";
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
                + "realname=" + (realNameOn ? "1" : "0") + "\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    private void Log(string s)
    {
        try
        {
            File.AppendAllText(Path.Combine(dataDir, "CarShare.log"),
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
            if (!string.IsNullOrEmpty(zh) && !zh.StartsWith("~") && zh != "NULL") return zh;
            return label;
        }
        catch { return ""; }
    }

    private static string MakeName(int model)
    {
        try
        {
            string label = Function.Call<string>(Hash.GET_MAKE_NAME_FROM_VEHICLE_MODEL, model);
            if (string.IsNullOrEmpty(label)) return "";
            string zh = Game.GetLocalizedString(label);
            if (!string.IsNullOrEmpty(zh) && !zh.StartsWith("~") && zh != "NULL") return zh;
            return label;
        }
        catch { return ""; }
    }

    // ---------------- 存档 ----------------
    private static int ToInt(string s, int def)
    {
        int v;
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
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
        Ped p = Game.Player.Character;
        if (p == null || !p.IsInVehicle()) { Notify("~y~不在车上，无法存车"); return; }
        StoreVehicle(p.CurrentVehicle);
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
            cars.Add(r);
            SaveCars();
            pendingRebuild = true;

            Notify((updated ? "~g~已更新：" : "~g~已入库：") + NameOf(r) + "  " + r.Plate + "  外观件 " + r.Mods + " 项　性能件已满级");
            Log("store " + NameOf(r) + " " + r.Plate + " mods=" + r.Mods + " toggles=" + r.Toggles + " by " + r.Owner + " updated=" + updated);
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
        string n = NameOf(r);
        if (string.IsNullOrEmpty(n)) return "未知";
        if (n.StartsWith("车型 ")) return "未知";   // 没有真名、也没存中文名的老记录
        foreach (string mb in MultiBrands)
            if (n.StartsWith(mb, StringComparison.OrdinalIgnoreCase))
                return CanonBrand(mb);
        int sp = n.IndexOf(' ');
        return CanonBrand(sp > 0 ? n.Substring(0, sp) : n);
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
        list.Sort(StringComparer.OrdinalIgnoreCase);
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
    private void ShowPreview(CarRec r)
    {
        try
        {
            if (!previewOn || r == null) { HidePreview(); return; }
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

    // ---------------- 修复 ----------------
    private void RepairCurrent()
    {
        try
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.IsInVehicle()) { Notify("~y~先坐进要修的车里"); return; }
            Vehicle v = p.CurrentVehicle;

            Function.Call(Hash.SET_VEHICLE_FIXED, v);
            Function.Call(Hash.SET_VEHICLE_BODY_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_ENGINE_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_PETROL_TANK_HEALTH, v, 1000.0f);
            Function.Call(Hash.SET_VEHICLE_DIRT_LEVEL, v, 0.0f);
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, v, false);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, v, true, true, false);

            Notify("~g~已修好：车况、引擎、油箱满，车身不脏");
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
            Notify("~y~" + NameOf(r) + " " + r.Plate + " 之前在别处，已收回");
            Log("reclaim " + NameOf(r) + " " + r.Plate);
        }
        catch (Exception ex) { Log("reclaim error: " + ex.Message); }
    }

    private void CallCar(CarRec r)
    {
        try
        {
            if (!Function.Call<bool>(Hash.IS_MODEL_VALID, r.Model)) { Notify("~r~车型不存在"); return; }

            // 独占：库里每台车世界上只允许存在一台。叫车时先把别处的同款收回来
            ReclaimExisting(r);

            Ped p = Game.Player.Character;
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
            ReapplyAll(v, r);
            pendingApply.Add(new PaintJob { V = v, Rec = r });   // 下一帧再套一次，防止 GTA 吞掉改装
            int nowMs = Game.GameTime;
            delayed.Add(new DelayedApply { V = v, Rec = r, Due = nowMs + 150, Tag = "+150ms" });
            delayed.Add(new DelayedApply { V = v, Rec = r, Due = nowMs + 600, Tag = "+600ms" });
            delayed.Add(new DelayedApply { V = v, Rec = r, Due = nowMs + 1500, Tag = "+1500ms" });
            if (r.Cust1 || r.Cust2) pendingPaint.Add(new PaintJob { V = v, Rec = r });

            spawned.Add(v.Handle);
            active[KeyOf(r.Model, r.Plate)] = v.Handle;
            AddBlip(v, r);
            Notify("~g~已叫出：" + NameOf(r) + "  " + r.Plate + "（原属 " + ShortOwner(r.Owner) + "，改装 " + r.Mods + " 项）");
            Log("call " + NameOf(r) + " " + r.Plate + " mods=" + r.Mods + " pc=" + r.PrimColor + " cust1=" + r.Cust1);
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

    private class DelayedApply
    {
        public Vehicle V;
        public CarRec Rec;
        public int Due;
        public string Tag = "";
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
            if (p == null || !p.IsInVehicle()) { Notify("~y~先坐进要归还的车里"); return; }
            Vehicle v = p.CurrentVehicle;

            bool known = spawned.Contains(v.Handle);
            if (!known)
            {
                foreach (CarRec r in cars) if (r.Model == v.Model.Hash) { known = true; break; }
            }
            if (!known) { Notify("~y~这辆车不在共享车库里，不归还（防止误删私人车）"); return; }

            Vector3 outPos = v.Position + v.RightVector * -2.2f;
            p.Position = outPos;
            RemoveBlip(v.Handle);
            spawned.Remove(v.Handle);
            string plate = "";
            try { plate = v.Mods.LicensePlate; } catch { }
            active.Remove(KeyOf(v.Model.Hash, plate));
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v, true, true);
            v.Delete();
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
                     : view == 7 ? "当前车辆"
                     : view == 8 ? "收藏"
                     : view == 9 ? "展示"
                     : view == 13 ? "改装 · 档位"
                     : view == 12 ? "改装"
                     : view == 11 ? (showTarget == 1 ? "展示 · 引擎" : showTarget == 2 ? "展示 · 车灯" : "展示 · 敞篷")
                     : view == 10 ? "展示 · 部件"
                     : "全部车辆";
                mSub = "共 " + cars.Count + " 台";
                if (onRoad > 0) mSub += " · 在路上 " + onRoad;
            }
            mainMenu = new NativeMenu(mTitle, mSec + "　·　" + mSub);
            mainMenu.ItemCount = CountVisibility.Always;
            mainMenu.MaxItems = 11;
            mainMenu.HeaderBehavior = HeaderBehavior.ShowIfRequired;

            // 第 0 行永远是个不干活的占位行：开菜单那一下的 A 会被 LemonUI 当成"确认"，
            // 落到第一台车上就会直接把车叫出来（收藏车在最上面时尤其明显）
            AddDummyRow();

            Ped ped = Game.Player.Character;
            bool inCar = ped != null && ped.IsInVehicle();

            Vehicle curV = inCar ? ped.CurrentVehicle : null;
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

            // 当前车辆页：收藏 / 保存 / 回收 / 修复 / 展示 / 危险操作 / 返回
            if (view == 7)
            {
                if (!inCar || curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没坐车", "先坐进一台车，这里才有内容"));
                }
                else
                {
                    string probe;
                    try
                    {
                        CarRec pv = Capture(curV, true);
                        probe = "识别到：改装 " + pv.Mods + " 项 [" + ModDump(pv) + "]"
                            + " · 主漆 " + pv.PrimColor + (pv.Cust1 ? "(自定义)" : "")
                            + " · 副漆 " + pv.SecColor + (pv.Cust2 ? "(自定义)" : "")
                            + " · 车牌 " + pv.Plate;
                    }
                    catch (Exception ex) { probe = "识别失败：" + ex.Message; }

                    bool favNow = curRec != null && curRec.Fav == 1;
                    NativeItem favIt = new NativeItem(favNow ? "★ 取消收藏本车" : "☆ 收藏本车（进「收藏车辆」页）",
                        curRec != null ? "收藏的车只出现在主菜单的「收藏车辆」里，不再混进普通列表" : "先坐进一台已入库的车");
                    favIt.Enabled = curRec != null;
                    CarRec fc = curRec;
                    favIt.Activated += delegate
                    {
                        if (fc == null) return;
                        fc.Fav = fc.Fav == 1 ? 0 : 1;
                        SaveCars();
                        pendingRebuild = true;
                        Notify(fc.Fav == 1 ? "~g~已收藏：" + NameOf(fc) : "~y~已取消收藏：" + NameOf(fc));
                    };
                    try
                    {
                        favIt.Colors.TitleNormal = FavGold;
                        favIt.Colors.TitleHovered = Color.FromArgb(255, 120, 78, 0);
                    }
                    catch { }
                    mainMenu.Add(favIt);

                    NativeItem save = new NativeItem(curInLib ? "保存：更新本车记录" : "保存：存入本车（新车入库）", probe);
                    save.Activated += delegate { StoreCurrent(); pendingRebuild = true; };
                    mainMenu.Add(save);

                    NativeItem giveBack = new NativeItem("回收：让这辆车离场", "车库记录保留，只是把它从世界里收走");
                    giveBack.Activated += delegate { ReturnCurrent(); pendingRebuild = true; };
                    mainMenu.Add(giveBack);

                    NativeItem repair = new NativeItem("修复：整车修好、油加满", "顺手清干净、洗车，不用跑改装店");
                    repair.Activated += delegate { RepairCurrent(); pendingRebuild = true; };
                    mainMenu.Add(repair);

                    NativeItem maxp = new NativeItem("一键性能满改", "");
                    maxp.Activated += delegate { MaxPerfManual(); };
                    mainMenu.Add(maxp);

                    mainMenu.Add(new NativeSeparatorItem());

                    NativeItem show = new NativeItem("车辆展示", "");
                    show.Activated += delegate { view = 9; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(show);

                    NativeItem tune = new NativeItem("外观改装", "");
                    tune.Activated += delegate { view = 12; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(tune);

                    NativeItem del = new NativeItem("⚠ 危险操作：删除本车…",
                        curRec != null ? "进下一页还要连按两次才真删，3 秒内有效" : "先坐进一台已入库的车");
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

                NativeItem back7 = new NativeItem("← 返回车库", "回主菜单（手柄 B / 鼠标右键也行）");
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
                NativeItem back8 = new NativeItem("← 返回车库", "回到主菜单");
                back8.Activated += delegate { view = 0; holdIdx = 1; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back8);
                mainMenu.Add(new NativeSeparatorItem());

                int fi = 0;
                foreach (CarRec rec in orderedAll)
                {
                    if (rec.Fav != 1) continue;
                    fi++;
                    mainMenu.Add(MakeCarRow(mainMenu, rec, fi, curModel, curPlate, inCar));
                }
                if (fi == 0)
                    mainMenu.Add(new NativeItem("还没有收藏的车", "坐进一台车 → 当前车辆 → ☆ 收藏本车"));

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);
                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = 0; }
                Log("menu built (favorites view), n=" + fi);
                return;
            }

            // 展示页（三级入口）：部件 / 引擎 / 车灯 / 敞篷
            if (view == 9)
            {
                if (!inCar || curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没坐车", "展示功能作用在你坐着的这台车上"));
                }
                else
                {
                    int veh = curV.Handle;

                    NativeItem parts = new NativeItem("部件：车门 / 引擎盖 / 后备箱", "回车＝进部件页（照线上互动菜单排的，最后一个选项是「全部关上」）");
                    parts.Activated += delegate { view = 10; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(parts);

                    NativeItem eng = new NativeItem("引擎：着车 / 熄火", "回车进去选；原地着车可以听怠速、看排气");
                    eng.Activated += delegate { showTarget = 1; view = 11; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(eng);

                    NativeItem lights = new NativeItem("车灯：开 / 关", "回车进去选；地库 / 夜里看灯效");
                    lights.Activated += delegate { showTarget = 2; view = 11; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(lights);

                    NativeItem roof = new NativeItem("敞篷：收起 / 升起", "回车进去选；不是敞篷车按了没反应");
                    roof.Activated += delegate { showTarget = 3; view = 11; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                    mainMenu.Add(roof);
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back9 = new NativeItem("← 返回当前车辆", "回上一页（手柄 B / 鼠标右键也行）");
                back9.Activated += delegate { view = 7; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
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
                if (!inCar || curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没坐车", "先坐进一台车"));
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

                    NativeItem allShut = new NativeItem("全部关上（None）", "线上的「None」就是这个，一键全关，开车前记得按");
                    allShut.Activated += delegate
                    {
                        for (int di = 0; di < 8; di++) SetDoorOpen(veh, di, false);
                        Notify("~g~全部关上");
                    };
                    mainMenu.Add(allShut);

                    NativeItem allOpen = new NativeItem("全部打开", "一口气全开，适合拍照；行驶中门会自己关 / 掉");
                    allOpen.Activated += delegate
                    {
                        for (int di = 0; di < 8; di++) SetDoorOpen(veh, di, true);
                        Notify("~g~全部打开");
                    };
                    mainMenu.Add(allOpen);
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back10 = new NativeItem("← 返回展示", "回上一页（手柄 B / 鼠标右键也行）");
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
                if (!inCar || curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没坐车", "先坐进一台车"));
                }
                else
                {
                    int veh = curV.Handle;

                    if (showTarget == 1)
                    {
                        NativeItem on = new NativeItem("着车", "引擎起动，可以听怠速、看排气");
                        on.Activated += delegate
                        {
                            try { Function.Call(Hash.SET_VEHICLE_ENGINE_ON, veh, true, true, false); Notify("~g~引擎已着车"); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(on);

                        NativeItem off = new NativeItem("熄火", "关掉引擎；下车前按一下");
                        off.Activated += delegate
                        {
                            try { Function.Call(Hash.SET_VEHICLE_ENGINE_ON, veh, false, true, false); Notify("~y~引擎已熄火"); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(off);
                    }
                    else if (showTarget == 2)
                    {
                        NativeItem on = new NativeItem("打开车灯", "地库、夜里看灯效");
                        on.Activated += delegate
                        {
                            try { Function.Call(Hash.SET_VEHICLE_LIGHTS, veh, 1); Notify("~g~车灯已开"); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(on);

                        NativeItem off = new NativeItem("关掉车灯", "恢复自动灯光");
                        off.Activated += delegate
                        {
                            try { Function.Call(Hash.SET_VEHICLE_LIGHTS, veh, 0); Notify("~y~车灯已关"); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(off);
                    }
                    else
                    {
                        NativeItem down = new NativeItem("收起车顶", "敞篷车才会有动作，收放要几秒");
                        down.Activated += delegate
                        {
                            try { Function.Call(Hash.LOWER_CONVERTIBLE_ROOF, veh, true); Notify("~g~车顶收起中"); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(down);

                        NativeItem up = new NativeItem("升起车顶", "没反应说明这台车不是敞篷");
                        up.Activated += delegate
                        {
                            try { Function.Call(Hash.RAISE_CONVERTIBLE_ROOF, veh, true); Notify("~g~车顶升起中"); }
                            catch (Exception ex) { Notify("~r~失败：" + ex.Message); }
                        };
                        mainMenu.Add(up);
                    }
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back11 = new NativeItem("← 返回展示", "回上一页（手柄 B / 鼠标右键也行）");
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
                if (!inCar || curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没坐车", "先坐进一台车"));
                }
                else
                {
                    Vehicle v12 = curV;
                    VehicleModCollection m12 = v12.Mods;
                    // 这里绝对不能调 InstallModKit：SET_VEHICLE_MOD_KIT 会把已经装好的改装件
                    // 重置成套件默认值，等于每进一次改装列表就把上一件改的东西抹掉

                    int added = 0;
                    int row = 0;
                    foreach (VehicleModType t in ModOrder)
                    {
                        int cnt = 0, cur = -1;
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
                        NativeItem it = new NativeItem(ModName(tt), "");
                        it.Activated += delegate { modSlot = (int)tt; view = 13; pendingRebuild = true; holdIdx = -1; navLockUntil = Game.GameTime + 200; };
                        mainMenu.Add(it);
                        row++;
                    }

                    if (added == 0)
                        mainMenu.Add(new NativeItem("这台车没有可用改装槽", "套件装不上或这台车本身就是纯外观件车型"));
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back12 = new NativeItem("← 返回当前车辆", "回上一页（手柄 B / 鼠标右键也行）");
                back12.Activated += delegate { view = 7; pendingRebuild = true; holdIdx = 6; navLockUntil = Game.GameTime + 200; };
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
                if (!inCar || curV == null)
                {
                    mainMenu.Add(new NativeItem("现在没坐车", "先坐进一台车"));
                }
                else
                {
                    Vehicle v13 = curV;
                    VehicleModType t13 = (VehicleModType)modSlot;
                    int cnt = 0, cur = -1;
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
                    NativeItem stock = new NativeItem("原厂 / 不装" + (cur < 0 ? "　✓ 现在是这个" : ""), "");
                    stock.Activated += delegate { ApplyMod(sv13, st13, -1); holdIdx = 0; };
                    mainMenu.Add(stock);

                    for (int i = 0; i < cnt; i++)
                    {
                        int lv = i;
                        NativeItem it = new NativeItem("第 " + (i + 1) + " 档" + (cur == i ? "　✓ 现在是这个" : ""),
                            "");
                        it.Activated += delegate { ApplyMod(sv13, st13, lv); holdIdx = lv + 1; };
                        mainMenu.Add(it);
                    }
                }

                mainMenu.Add(new NativeSeparatorItem());
                NativeItem back13 = new NativeItem("← 返回改装列表", "回上一页（手柄 B / 鼠标右键也行）");
                back13.Activated += delegate { view = 12; pendingRebuild = true; holdIdx = slotRow; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back13);

                mainMenu.SelectedIndexChanged += OnMenuSelection;
                pool.Add(mainMenu);

                // 光标一动就套上那档（不写盘），跟改装店一样的实时预览
                // 只有外观件才做「光标一动就换上」的实时预览；引擎/刹车/变速箱这种
                // 数据件必须回车才装（用户要求），也避免来回切档搞出奇怪的数值问题
                Vehicle pv13 = curV;
                VehicleModType pt13 = (VehicleModType)modSlot;
                bool previewLive = IsVisualMod(pt13);
                mainMenu.SelectedIndexChanged += delegate
                {
                    if (!previewLive) return;
                    try
                    {
                        int i = mainMenu.SelectedIndex;
                        if (!inCar || pv13 == null || !pv13.Exists()) return;
                        VehicleModCollection mm = pv13.Mods;
                        if (!mm.Contains(pt13)) return;
                        VehicleMod mod = mm[pt13];
                        int want = i - 1;                       // 0 是原厂行
                        if (want > mod.Count - 1) return;       // 落到分隔别/返回行，不动
                        if (mod.Index != want) mod.Index = want;
                    }
                    catch { }
                };

                if (wasVisible) { mainMenu.Visible = true; mainMenu.SelectedIndex = holdIdx >= 0 ? holdIdx : 0; }
                Log("menu built (tune slot view " + modSlot + ")");
                return;
            }

            // 危险操作页：只有返回 + 删除，删除要连按两次（3 秒窗口）
            if (view == 6)
            {
                NativeItem backD = new NativeItem("← 返回当前车辆", "什么都不做，直接回去");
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
                        "3 秒内再按一次才真删：车库记录 + 世界上这台车 + 地图图标，不可恢复；超时自动取消");
                    confirm.Activated += delegate
                    {
                        if (Game.GameTime > confirmUntil)
                        {
                            pendingDestroy = null;
                            pendingRebuild = true;
                            Notify("~y~超时，已取消（没有删除）");
                            return;
                        }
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

                    NativeItem cancel = new NativeItem("取消（不删）", "回到这一页，什么都不做");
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
                    bool ready = curRec != null && Game.GameTime >= dangerUnlockAt;
                    string wait = Game.GameTime < dangerUnlockAt ? "（稍等…）" : "";
                    NativeItem del = new NativeItem("删除当前车（记录 + 车辆）" + wait,
                        curRec != null
                            ? "必须先连按两次：这一次只是准备，下一次才是真删；3 秒内不按会自动取消"
                            : "先坐进一台已入库的车再来");
                    del.Enabled = ready;
                    CarRec dc2 = curRec;
                    del.Activated += delegate
                    {
                        if (dc2 == null) return;
                        pendingDestroy = dc2;
                        confirmUntil = Game.GameTime + 3000;
                        pendingRebuild = true;
                        navLockUntil = Game.GameTime + 200;
                        Notify("~y~再按一次才真删，3 秒内有效");
                    };
                    mainMenu.Add(del);

                    mainMenu.Add(new NativeItem("这里只放删除，别的操作都在主菜单",
                        "防止删除和常用项挨太近导致误触"));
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
                NativeItem back0 = new NativeItem("← 返回车库", "回到分类入口和汽车列表");
                back0.Activated += delegate { view = 0; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back0);
                mainMenu.Add(new NativeSeparatorItem());

                List<string> brands = BrandList();
                if (brands.Count == 0)
                    mainMenu.Add(new NativeItem("车库里还没有车", "坐进一辆车，菜单里会出现「存入当前车」"));
                foreach (string b in brands)
                {
                    int bn = 0;
                    foreach (CarRec r0 in cars) if (BrandOf(r0) == b) bn++;

                    NativeItem bi = new NativeItem(b + "（" + bn + "）", "回车＝只看 " + b + " 的全部车");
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
                NativeItem backB = new NativeItem("← 返回品牌一览", "回到全部品牌");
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
                    mainMenu.Add(new NativeItem("这个品牌已经没有车了", "回车「← 返回品牌一览」回到上一级"));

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

                NativeItem back = new NativeItem("← 返回车库", "回到分类入口和汽车列表");
                back.Activated += delegate { view = 0; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(back);
                mainMenu.Add(new NativeSeparatorItem());

                if (src.Count == 0)
                    mainMenu.Add(new NativeItem("这一类还没有车", "坐进这类载具后选「存入当前车」"));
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

            // ① 当前车辆（坐进车里才有）：保存 / 回收 / 修复 / 收藏 / 车门 / 删除 都收进二级页
            if (inCar && curV != null)
            {
                string curName = curRec != null ? NameOf(curRec) : "未入库";
                NativeItem curEntry = new NativeItem("当前车辆：" + curName + "　" + curPlate,
                    "回车＝保存记录 / 回收 / 修复 / 收藏 / 开关车门 / 删除");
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
                NativeItem favEntry = new NativeItem("★ 收藏车辆（" + favCount + "）", "回车＝只看收藏的车");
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
                mainMenu.Add(new NativeItem("★ 收藏车辆（0）", "坐进一台车 → 当前车辆 → ☆ 收藏本车"));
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
                    "回车＝按厂商品牌分组看，同品牌的车集中在一页");
                brandEntry.Activated += delegate { view = 4; pendingRebuild = true; navLockUntil = Game.GameTime + 200; };
                mainMenu.Add(brandEntry);
                anyCat = true;
            }
            if (anyCat) mainMenu.Add(new NativeSeparatorItem());

            if (cars.Count == 0)
                mainMenu.Add(new NativeItem("车库是空的", "坐进一辆车，菜单里会出现「当前车辆」入口"));
            int k = 0;
            foreach (CarRec rec in listCar)
            {
                if (rec.Fav == 1) continue;   // 收藏车在「收藏车辆」二级页里
                k++;
                mainMenu.Add(MakeCarRow(mainMenu, rec, k, curModel, curPlate, inCar));
            }

            NativeItem pvTog = new NativeItem("车辆预览：" + (previewOn ? "开" : "关"),
                "开＝光标停在车名上时，在你右前方摆出这台实体车（无碰撞、车门锁死、开不走）；关＝完全不生成");
            pvTog.Activated += delegate
            {
                previewOn = !previewOn;
                HidePreview();
                SaveSettings();
                pendingRebuild = true;
                Notify(previewOn ? "~g~预览已开启" : "~y~预览已关闭");
            };
            mainMenu.Add(pvTog);

            NativeItem reload = new NativeItem("重新读取车库文件", "改过 garage.txt 之后点这里");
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
        if (isCur) desc += "　　回车＝更新本车记录（不换车）";
        else if (inCar) desc += "　　回车＝存下现在的车，换上这台";
        else desc += "　　回车＝叫到身边";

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
        NativeItem dummy = new NativeItem("↑↓ 选择 · 回车 使用",
            "占位行：防止开菜单时的按键直接触发第一台车");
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
        NativeItem it = new NativeItem("打开 · " + title, "回车＝立刻弹开；收回用下面「全部关上」");
        int d = door; int h = veh; string nm = title;
        it.Activated += delegate
        {
            SetDoorOpen(h, d, true);
            Notify("~g~已打开：" + nm);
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
        NativeItem it = new NativeItem(title + "（" + count + "）", "回车＝只看这一类");
        it.Activated += delegate
        {
            view = target;
            pendingRebuild = true;
            navLockUntil = Game.GameTime + 200;
        };
        try { it.Colors.TitleNormal = Color.FromArgb(255, 245, 245, 245); it.Colors.TitleHovered = Color.Black; } catch { }
        return it;
    }

    private static string RowDesc(CarRec r)
    {
        StringBuilder sb = new StringBuilder();
        string mk = MakeName(r.Model);
        sb.Append(mk.Length > 0 ? mk : "未知车厂");
        string rn;
        if (realNameOn && realNames.TryGetValue(r.Model, out rn) && !string.IsNullOrEmpty(r.DispName))
            sb.Append("  ·  ").Append(r.DispName);
        sb.Append("  ·  改装 ").Append(r.Mods).Append(" 项");
        if (r.Cust1 || r.Cust2) sb.Append("  ·  自定义漆");
        if (!string.IsNullOrEmpty(r.Time)) sb.Append("  ·  入库 ").Append(r.Time);
        return sb.ToString();
    }

    // 车辆大类
    private static string GroupOf(int cls)
    {
        if (cls == 8 || cls == 13) return "摩托 / 两轮";
        if (cls == 15 || cls == 16) return "飞行器";
        if (cls == 14) return "船艇";
        return "汽车";
    }

    private List<CarRec> Ordered()
    {
        List<CarRec> list = new List<CarRec>();
        string[] groups = { "汽车", "摩托 / 两轮", "飞行器", "船艇" };
        foreach (string g in groups)
            foreach (CarRec r in cars)
                if (GroupOf(r.Cls) == g) list.Add(r);
        foreach (CarRec r in cars) if (!list.Contains(r)) list.Add(r);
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
            if (e.KeyCode != Keys.F6) return;
            ToggleMenu();
        }
        catch (Exception ex) { Log("key: " + ex.Message); }
    }

    private void ToggleMenu()
    {
        if (mainMenu == null) return;
        if (!mainMenu.Visible)
        {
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

            // 组合键按住期间压掉原版十字键，避免同时弹出电话 / 角色轮盘 / 切电台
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
            case 13: next = 12; holdIdx = slotRow; break;
            case 12: next = 7; holdIdx = 6; break;      // 回到「改装」那一行
            case 11: next = 9; holdIdx = showTarget; break;
            case 10: next = 9; holdIdx = 0; break;
            case 9: next = 7; holdIdx = 5; break;
            case 6: next = 7; pendingDestroy = null; holdIdx = 7; break;   // 回「危险操作」行
            case 5: next = 4; holdIdx = 0; break;
            default: next = 0; holdIdx = 1; break;      // 回主菜单停在「当前车辆」那行
        }
        view = next;
        pendingRebuild = true;
        mainMenu.Visible = true;                        // 别让游戏顺手把菜单关掉
        navLockUntil = Game.GameTime + 200;
    }

    // 外观件：光标一动就能看到效果，适合实时预览；其余（引擎/刹车/变速箱等）必须回车才装
    private static bool IsVisualMod(VehicleModType t)
    {
        switch (t)
        {
            case VehicleModType.Spoilers:
            case VehicleModType.FrontBumper:
            case VehicleModType.RearBumper:
            case VehicleModType.SideSkirt:
            case VehicleModType.Exhaust:
            case VehicleModType.Roof:
            case VehicleModType.Hood:
            case VehicleModType.Grille:
            case VehicleModType.Frame:
            case VehicleModType.Ornaments:
            case VehicleModType.TrimDesign:
            case VehicleModType.Dashboard:
            case VehicleModType.DialDesign:
            case VehicleModType.Seats:
            case VehicleModType.SteeringWheels:
            case VehicleModType.Plaques:
            case VehicleModType.Trunk:
            case VehicleModType.Hydraulics:
            case VehicleModType.ArchCover:
            case VehicleModType.Aerials:
            case VehicleModType.Trim:
            case VehicleModType.Tank:
            case VehicleModType.Windows:
            case VehicleModType.PlateHolder:
            case VehicleModType.VanityPlates:
                return true;
            default:
                return false;
        }
    }

    // 性能件一键满级：引擎 / 刹车 / 变速箱 / 装甲（防御）直接顶到最高档，不用用户一档一档点
    private void MaxOutPerformance(Vehicle v)
    {
        try
        {
            if (v == null || !v.Exists()) return;
            VehicleModCollection m = v.Mods;
            // 注意：这里不装套件。SET_VEHICLE_MOD_KIT 会把车上已有的改装件重置，
            // 在"改完一件顺手顶性能件"这种场景里调用会把刚改的那件抹掉
            VehicleModType[] perf = { VehicleModType.Engine, VehicleModType.Brakes, VehicleModType.Transmission, VehicleModType.Armor };
            foreach (VehicleModType t in perf)
            {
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
            if (p == null || !p.IsInVehicle()) { Notify("~y~先坐进要满改的车里"); return; }
            Vehicle v = p.CurrentVehicle;
            VehicleModCollection m = v.Mods;

            // 先记住当前外观件：装套件那一下会把这些重置，最后要写回去
            CarRec keep = Capture(v, true);
            try { m.InstallModKit(); } catch { }

            StringBuilder sb = new StringBuilder();
            VehicleModType[] perf = { VehicleModType.Engine, VehicleModType.Brakes, VehicleModType.Transmission, VehicleModType.Armor };
            foreach (VehicleModType t in perf)
            {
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

            // 外观件写回去
            foreach (VehicleModType t in ModOrder)
            {
                int ix = keep.ModIdx[(int)t];
                if (ix < 0) continue;
                try { if (m.Contains(t)) m[t].Index = ix; } catch { }
            }

            bool saved = SaveAfterMod(v);
            Notify("~g~满改：" + sb.ToString().Trim() + (saved ? "" : "（未入库）"));
            Log("manual maxperf " + sb.ToString() + " saved=" + saved);
            pendingRebuild = true;
        }
        catch (Exception ex) { Notify("~r~满改失败：" + ex.Message); Log("maxperf error: " + ex); }
    }

    // 改装槽的中文名
    private static readonly VehicleModType[] ModOrder = new VehicleModType[]
    {
        // 改装菜单只留外观件：悬挂、前/后保险杠、尾翼、中网、车顶、排气、引擎盖
        // 引擎 / 刹车 / 变速箱 / 装甲 属于性能件，入库和叫车时自动满级，不再列出来让用户点
        VehicleModType.Suspension, VehicleModType.FrontBumper, VehicleModType.RearBumper, VehicleModType.Spoilers,
        VehicleModType.Grille, VehicleModType.Roof, VehicleModType.Exhaust, VehicleModType.Hood
    };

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
            int cnt = -1;
            try { if (m.Contains(t)) cnt = m[t].Count; } catch { }
            int before = -99;
            try { if (m.Contains(t)) before = m[t].Index; } catch { }

            int back = -99;
            if (idx < 0)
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

            // 从这一刻起盯住这件，被刷回去就重写（最多 6 次）
            fixV = v; fixT = t; fixIdx = idx; fixTries = 0; fixDue = Game.GameTime + 120;

            Notify("~g~" + ModName(t) + " → " + (idx < 0 ? "原厂" : "第 " + (idx + 1) + " 档") + (saved ? "" : "（这台车还没入库，先按「保存」）"));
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

            // 刚写完的改装件盯 6 次（每次间隔 120ms）：被游戏刷回原值就再写一遍
            if (fixV != null && Game.GameTime >= fixDue)
            {
                if (!fixV.Exists()) { fixV = null; }
                else if (fixTries >= 6) { Log("mod fix giveup " + ModName(fixT) + " want=" + fixIdx); fixV = null; }
                else
                {
                    try
                    {
                        VehicleModCollection mf = fixV.Mods;
                        int curF = -99;
                        if (mf.Contains(fixT)) curF = mf[fixT].Index;
                        if (curF == fixIdx) { Log("mod ok " + ModName(fixT) + " idx=" + fixIdx); fixV = null; }
                        else
                        {
                            if (mf.Contains(fixT)) mf[fixT].Index = fixIdx;
                            fixTries++;
                            fixDue = Game.GameTime + 120;
                            Log("mod refix " + ModName(fixT) + " try=" + fixTries + " cur=" + curF + " want=" + fixIdx);
                        }
                    }
                    catch (Exception ex) { Log("mod fix err " + ex.Message); fixV = null; }
                }
            }

            // 叫车后延迟重套几次：刚刷出来的车模型还在流式加载，太早写改装会被游戏冲回默认
            if (delayed.Count > 0)
            {
                int nowT = Game.GameTime;
                for (int i = delayed.Count - 1; i >= 0; i--)
                {
                    DelayedApply d = delayed[i];
                    if (d == null || d.V == null || !d.V.Exists()) { delayed.RemoveAt(i); continue; }
                    if (nowT < d.Due) continue;
                    ReapplyAll(d.V, d.Rec);
                    Log("reapply " + d.Tag + " " + d.Rec.Plate + " mods=" + d.Rec.Mods);
                    delayed.RemoveAt(i);
                }
            }

            // 刚坐进一台车：如果这台车在库里有记录（同型号 + 同车牌），把记录套回去，
            // 这样重开游戏直接开自己的车，改装也是对的
            try
            {
                Ped pNow = Game.Player.Character;
                Vehicle cvNow = (pNow != null && pNow.Exists() && pNow.IsInVehicle()) ? pNow.CurrentVehicle : null;
                if (cvNow != null && cvNow.Exists())
                {
                    if (cvNow.Handle != lastSeenVehHandle)
                    {
                        lastSeenVehHandle = cvNow.Handle;
                        string plateNow = "";
                        int modelNow = 0;
                        try { plateNow = cvNow.Mods.LicensePlate; modelNow = cvNow.Model.Hash; } catch { }
                        if (plateNow != null && plateNow.Length > 0)
                        {
                            for (int i = 0; i < cars.Count; i++)
                            {
                                if (cars[i].Model == modelNow && cars[i].Plate == plateNow)
                                {
                                    ReapplyAll(cvNow, cars[i]);
                                    Log("auto reapply on enter " + plateNow + " mods=" + cars[i].Mods);
                                    break;
                                }
                            }
                        }
                    }
                }
                else lastSeenVehHandle = 0;
            }
            catch { }

            // 危险操作页的确认窗口：超时自动取消（不重建菜单，避免把光标顶回第一行）
            if (view == 6 && pendingDestroy != null && Game.GameTime > confirmUntil)
            {
                pendingDestroy = null;
                pendingRebuild = true;
                Notify("~y~已超时，未删除任何东西");
            }

            HandleGamepad();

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

            if (previewVeh != null && (mainMenu == null || !mainMenu.Visible)) HidePreview();

            if (mainMenu != null && mainMenu.Visible)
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
            if (mainMenu != null && mainMenu.Visible && Game.GameTime < navLockUntil)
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
