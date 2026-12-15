# N.O.S. Nitro Overdrive System 1.9.7 — dll 补丁脚本
# 用途：让 CarShare 刷出的每台车都带同一套氮气默认配置，并让改装店价格全为 0
# 前提：游戏进程已退出；参数指向未打补丁的基线 dll
#
# 示例：
#   .\build_fixed.ps1 `
#     -GameDir "E:\Games\GTAVEnhanced" `
#     -Baseline "E:\Games\GTAVEnhanced\scripts\N.O.S - Nitro Overdrive System.dll.bak_ilpatch" `
#     -Cecil "C:\tools\cecil\lib\netstandard2.0\Mono.Cecil.dll"

param(
    [Parameter(Mandatory = $true)][string]$Baseline,
    [Parameter(Mandatory = $true)][string]$Cecil,
    [string]$Output = "fixed.dll",
    [string]$GameDir = ""
)

$ErrorActionPreference = "Stop"
Add-Type -Path $Cecil

if (-not (Test-Path -LiteralPath $Baseline)) { throw "基线 dll 不存在: $Baseline" }
if (Get-Process -Name "GTA5_Enhanced" -ErrorAction SilentlyContinue) { throw "请先退出游戏再打补丁" }

$work = Join-Path ([System.IO.Path]::GetTempPath()) ("nos_patch_" + [guid]::NewGuid().ToString("N") + ".dll")
Copy-Item -LiteralPath $Baseline -Destination $work -Force

$rp = [Mono.Cecil.ReaderParameters]::new(); $rp.InMemory = $true
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($work, $rp)
$mod = $asm.MainModule

# ---------- 1) 17 个报价方法清零 ----------
$priceTargets = @(
  @('FlameColorPolicy','Price'), @('FlameSizeCustomization','Price'), @('FlameSizeCustomization','Quote'),
  @('FlameCustomization','Quote'), @('FlameCustomization','ColorPrice'), @('FlameCustomization','PlasmaQuote'),
  @('NitroPass3Runtime','GarageQuote'), @('NitroPass3Runtime','PurgeQuote'), @('NitroPass3Runtime','BottlePrice'),
  @('NitroPass3Runtime','RecoveryPrice'), @('NitroPass3Runtime','Quote'), @('NitroPass3Runtime','QuoteFor'),
  @('NitroPass3Runtime','RecoveryQuoteFor'), @('NitroServiceManager','QuotePurge'),
  @('NitroServiceManager','QuoteBottle'), @('NitroServiceManager','QuoteRecovery'), @('NitroServiceManager','Quote')
)
$n = 0
foreach ($pair in $priceTargets) {
  $t = $mod.Types | Where-Object { $_.Name -eq $pair[0] } | Select-Object -First 1
  if (-not $t) { continue }
  foreach ($m in @($t.Methods | Where-Object { $_.Name -eq $pair[1] -and $_.HasBody -and $_.ReturnType.MetadataType -eq 'Int32' })) {
    $m.Body.Instructions.Clear(); $m.Body.Variables.Clear(); $m.Body.ExceptionHandlers.Clear()
    $il = $m.Body.GetILProcessor()
    $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_0))
    $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ret))
    $n++
  }
}
Write-Host "价格方法清零: $n"

# ---------- 2) VehicleSimulationState 无参构造写入默认值 ----------
$simType = $mod.Types | Where-Object { $_.Name -eq 'VehicleSimulationState' } | Select-Object -First 1
if (-not $simType) { throw "找不到 VehicleSimulationState" }
$ctor = $simType.Methods | Where-Object { $_.IsConstructor -and -not $_.IsStatic -and $_.Parameters.Count -eq 0 } | Select-Object -First 1
if (-not $ctor) { throw "找不到 VehicleSimulationState 无参构造" }
Write-Host ("构造签名: " + $ctor.FullName)

function New-Ldc([object]$v, [object]$ft) {
  $oc = [Mono.Cecil.Cil.OpCodes]
  switch ($ft.FullName) {
    'System.Int32' {
      $i = [int]$v
      if ($i -ge -1 -and $i -le 8) {
        $map = @{'-1'='Ldc_I4_M1';'0'='Ldc_I4_0';'1'='Ldc_I4_1';'2'='Ldc_I4_2';'3'='Ldc_I4_3';'4'='Ldc_I4_4';'5'='Ldc_I4_5';'6'='Ldc_I4_6';'7'='Ldc_I4_7';'8'='Ldc_I4_8'}
        return [Mono.Cecil.Cil.Instruction]::Create($oc::($map[[string]$i]))
      }
      if ($i -ge -128 -and $i -le 127) { return [Mono.Cecil.Cil.Instruction]::Create($oc::Ldc_I4_S, [sbyte]$i) }
      return [Mono.Cecil.Cil.Instruction]::Create($oc::Ldc_I4, $i)
    }
    'System.Boolean' { if ($v) { return [Mono.Cecil.Cil.Instruction]::Create($oc::Ldc_I4_1) } else { return [Mono.Cecil.Cil.Instruction]::Create($oc::Ldc_I4_0) } }
    'System.Int64' { return [Mono.Cecil.Cil.Instruction]::Create($oc::Ldc_I8, [int64]$v) }
    'System.Double' { return [Mono.Cecil.Cil.Instruction]::Create($oc::Ldc_R8, [double]$v) }
    'System.String' { return [Mono.Cecil.Cil.Instruction]::Create($oc::Ldstr, [string]$v) }
    default { throw "不支持的类型: $($ft.FullName) 字段值 $v" }
  }
}

$defaults = [ordered]@{
  'SelectedFlameStyle'      = 3        # Plasma Jet
  'SelectedFlameSize'       = 2        # Large
  'SelectedFlameColor'      = 0        # Original（青色，写死）
  'SelectedPlasmaColor'     = 2
  'RecoverySystemLevel'     = 3        # Combined Overdrive
  'BottleUpgradeLevel'      = 2        # 180 单位
  'PurchasedFlameStyles'    = 63
  'PurchasedFlameSizes'     = 7
  'purchasedFlameColors'    = 15
  'PurchasedBottleLevels'   = 7
  'PurchasedRecoveryLevels' = 3
  'PurchasedPurgeLevels'    = 3
  'PurgeLevel'              = 3
  'NosSystemInstalled'      = $true
  'CapacityUnits'           = 180.0
  'ChargeUnits'             = 180.0    # 新车满瓶
  'FlameSelectionOrigin'    = 'Explicit'
  'DefaultFlameStyleGrant'  = 3
  'FlamePolicyVersion'      = 1
}

$body = $ctor.Body
$il = $body.GetILProcessor()
$ret = $body.Instructions[$body.Instructions.Count - 1]
if ($ret.OpCode.Name -ne 'ret') { throw "构造末尾不是 ret: $ret" }
Write-Host ("构造原指令数: " + $body.Instructions.Count)

foreach ($k in $defaults.Keys) {
  $f = $simType.Fields | Where-Object { $_.Name -eq $k } | Select-Object -First 1
  if (-not $f) { Write-Host "  [缺失字段] $k"; continue }
  $il.InsertBefore($ret, $il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0))
  $il.InsertBefore($ret, (New-Ldc $defaults[$k] $f.FieldType))
  $il.InsertBefore($ret, $il.Create([Mono.Cecil.Cil.OpCodes]::Stfld, $f))
  Write-Host ("  默认值: $k = " + $defaults[$k])
}

# ---------- 3) 写临时文件 → 校验 → 输出 ----------
$tmp = $work + ".out"
if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
$asm.Write($tmp)
$asm.Dispose()
if ((Get-Item -LiteralPath $tmp).Length -lt 500000) { throw "输出异常（体积过小，可能写失败）" }

$outFull = [System.IO.Path]::GetFullPath($Output)
Copy-Item -LiteralPath $tmp -Destination $outFull -Force
Remove-Item -LiteralPath $tmp -Force
Remove-Item -LiteralPath $work -Force -ErrorAction SilentlyContinue

Write-Host ("生成: $outFull (" + (Get-Item -LiteralPath $outFull).Length + " bytes)")
Write-Host "未覆盖游戏文件。自行备份后替换 scripts\N.O.S - Nitro Overdrive System.dll"
