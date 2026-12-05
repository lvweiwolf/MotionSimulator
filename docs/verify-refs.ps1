# 静态校验：PCMotion.exe 的引用能否在 bin\Debug 里全部解析（结合 exe.config 的绑定重定向）
$ErrorActionPreference = 'Stop'
$dir = 'F:\Git\Android\LCD20261109\PCMotion\bin\Debug'
$exe = Join-Path $dir 'PCMotion.exe'

# 1) 解析 exe.config 里的重定向
$map = @{}
[xml]$cfg = Get-Content (Join-Path $dir 'PCMotion.exe.config')
foreach ($ab in $cfg.configuration.runtime.assemblyBinding) {
    foreach ($dep in $ab.dependentAssembly) {
        $map[$dep.assemblyIdentity.name] = [version]$dep.bindingRedirect.newVersion
    }
}

# 2) 收集 exe 的直接引用 + 输出目录里可解析的 DLL 版本
$asm = [Reflection.Assembly]::LoadFile($exe)
$files = @{}
Get-ChildItem -Path $dir -Filter *.dll -Recurse | ForEach-Object {
    try {
        $n = [Reflection.AssemblyName]::GetAssemblyName($_.FullName)
        if (-not $files.ContainsKey($n.Name)) { $files[$n.Name] = @($n.Version, $_.FullName) }
    } catch { }
}

$missing = @(); $tooLow = @(); $ok = 0
foreach ($r in $asm.GetReferencedAssemblies()) {
    $name = $r.Name
    if ($name -in @('mscorlib','System','System.Core','System.Xml','System.Drawing','System.Windows.Forms',
                    'System.Data','System.Configuration','System.Design','System.Deployment',
                    'System.Web.Extensions','System.Windows.Forms.DataVisualization','System.Xml.Linq',
                    'System.Data.DataSetExtensions','System.Net.Http','Microsoft.CSharp')) {
        $ok++   # 框架程序集由 GAC / 参考程序集提供
        continue
    }
    if (-not $files.ContainsKey($name)) {
        if ($map.ContainsKey($name)) { $ok++ } else { $missing += "$name $($r.Version)" }
        continue
    }
    $have = $files[$name][0]
    $need = $r.Version
    if ($map.ContainsKey($name)) { $need = $map[$name] }
    if ($have -lt $need) { $tooLow += ("{0}: 需要 {1}，实际 {2}  ({3})" -f $name, $need, $have, $files[$name][1]) }
    else { $ok++ }
}

Write-Output ("引用总数={0}  可解析={1}" -f $asm.GetReferencedAssemblies().Count, $ok)
if ($missing.Count -eq 0) { Write-Output '缺失程序集: 无' } else { Write-Output '缺失程序集:'; $missing | ForEach-Object { Write-Output "  $_" } }
if ($tooLow.Count -eq 0) { Write-Output '版本不足: 无' } else { Write-Output '版本不足:'; $tooLow | ForEach-Object { Write-Output "  $_" } }

# 3) 附加：从输出目录加载类型（依赖从 bin\Debug 解析），验证不会抛 TypeLoadException
$onResolve = [System.ResolveEventHandler] {
    param($s, $e)
    $n = (New-Object System.Reflection.AssemblyName($e.Name)).Name
    $p = Join-Path $dir "$n.dll"
    if (Test-Path $p) { return [Reflection.Assembly]::LoadFrom($p) }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($onResolve)
try {
    $asm2 = [Reflection.Assembly]::LoadFrom($exe)
    $types = $asm2.GetTypes()
    $forms = $types | Where-Object { $_.BaseType -and $_.BaseType.FullName -eq 'System.Windows.Forms.Form' }
    Write-Output ("类型加载正常: 共 {0} 个类型，其中窗体 {1} 个，例如 {2}" -f $types.Count, $forms.Count, ($forms | Select-Object -First 1).FullName)
} catch {
    $msg = $_.Exception.Message
    if ($_.Exception.InnerException) { $msg = $_.Exception.InnerException.Message }
    Write-Output ("类型加载失败: {0}" -f $msg)
} finally {
    [AppDomain]::CurrentDomain.remove_AssemblyResolve($onResolve)
}
