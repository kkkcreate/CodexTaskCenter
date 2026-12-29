param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\System.Speech.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll') | ForEach-Object { '/reference:' + (Join-Path $fx $_) }
$opts = @('/nologo','/optimize+','/platform:x64','/codepage:65001','/reference:System.Web.Extensions.dll','/reference:System.Security.dll')
$source = Join-Path $PSScriptRoot 'src\CodexTaskCenter'
[void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'bin'))
$opts += "/win32manifest:$source\Shell\app.manifest"
$refs += '/reference:' + (Join-Path $fx 'System.Management.dll')
$refs += @('UIAutomationClient','UIAutomationTypes') | ForEach-Object { "/reference:$fx\WPF\$_.dll" }
foreach ($dll in 'System.Runtime','System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime','System.Threading.Tasks') {
    $refs += "/reference:$fx\$dll.dll"
}
foreach ($name in 'Foundation','ApplicationModel','Storage') {
    $refs += "/reference:$env:windir\System32\WinMetadata\Windows.$name.winmd"
}
# 生产和自检程序使用相同的源文件与资源，仅入口不同。
foreach ($item in (Get-ChildItem -LiteralPath $source -File -Recurse | Sort-Object FullName)) {
    # 编译器从项目根启动，避免在深层目录反复传入完整路径而超过系统命令长度。
    $relative = $item.FullName.Substring($PSScriptRoot.Length + 1)
    if ($item.Extension -eq '.xaml') { $opts += "/resource:$relative,$($item.Name)" }
    if ($item.Extension -eq '.cs' -and !($Test -and $item.Name -eq 'Main.cs')) { $opts += $relative }
}
# 依赖仅用于编译，锁定包版本和校验值，生成的程序仍可单文件运行。
Add-Type -AssemblyName System.IO.Compression.FileSystem
$lib = Join-Path $PSScriptRoot 'obj\markdown'
[void][IO.Directory]::CreateDirectory($lib)
$packages = @(
    'Markdig 0.41.3 DDECCCCF63F84A31638B754705D2C4AFF67A80E025F40EDF63C64910A6E7EC27'
    'System.Memory 4.6.0 3A10042B350CE9E11A1FDF4370668CCF6A452C6FEAFCDE0A556AAA881614385A'
    'System.Buffers 4.6.0 736425805075E8895F066B3960BB1308543F41E2A84BAA61D5AF6675192AFC97'
    'System.Runtime.CompilerServices.Unsafe 6.1.0 372AAAA51707BA6CD2C69B2044382E0F9486C1D50D1C16E8D0E39DCCB4C8CC25'
    'System.Numerics.Vectors 4.6.0 7CA4B7B964361E647AF6F3610C7A8F2D834EB77AA98E25903976431EF444D475'
    'AvalonEdit 6.3.1.120 8AC3E5AA2BB6178D92CBE72C7900A683FAB0AEE66A8EAFA481611C444DBEE3E3 ICSharpCode.AvalonEdit'
)
foreach ($package in $packages) {
    $name,$version,$hash,$library = $package.Split(' ')
    $id = $name.ToLowerInvariant()
    $archive = Join-Path $lib "$id.$version.nupkg"
    if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $hash) {
        Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/$id/$version/$id.$version.nupkg" -OutFile $archive
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $hash) { throw "Package checksum mismatch: $name" }
    }
    if (!$library) { $library = $name }
    $assembly = Join-Path $lib "$library.dll"
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("lib/net462/$library.dll"),$assembly,$true)
    } finally { $zip.Dispose() }
    $opts += "/resource:$assembly,Library.$library.dll"
    $refs += "/reference:$assembly"
}
$opts += '/resource:THIRD-PARTY.md,THIRD-PARTY.md'

# 终端页面及其脚本全部嵌入程序，运行时不用联网获取组件。
$terminal = Join-Path $PSScriptRoot 'obj\terminal'
[void][IO.Directory]::CreateDirectory($terminal)
$assets = @(
    @('webview2.nupkg','https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.3537.50/microsoft.web.webview2.1.0.3537.50.nupkg','5EA526BBD728ADDA0DA4D31219267E96460494A427E4894C4E09D9F320F4B9AA'),
    @('xterm.tgz','https://registry.npmjs.org/@xterm/xterm/-/xterm-5.5.0.tgz','BD954FA721872170188CC5D7E83E88DB3C83C9A18A4E8D24C2783D26491F59D2'),
    @('fit.tgz','https://registry.npmjs.org/@xterm/addon-fit/-/addon-fit-0.10.0.tgz','917AC44972453D5EED52EDC1E50260C76398CE48CF2290C2E60671102BBA0B33')
)
foreach($asset in $assets){
    $file,$url,$digest = $asset
    $archive = Join-Path $terminal $file
    if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $digest) {
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $archive
        if ((Get-FileHash -LiteralPath $archive).Hash -ne $digest) { throw "Package checksum mismatch: $file" }
    }
    if ($file -eq 'webview2.nupkg') {
        $zip = [IO.Compression.ZipFile]::OpenRead($archive)
        try {
            foreach ($entry in 'lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.Wpf.dll','runtimes/win-x64/native/WebView2Loader.dll','LICENSE.txt','NOTICE.txt'){
                $name = Split-Path $entry -Leaf
                $out = Join-Path $terminal $name
                [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($entry),$out,$true)
                if ($entry.StartsWith('lib/')) { $refs += "/reference:$out" }
                $opts += "/resource:$out,Terminal.$name"
            }
        } finally { $zip.Dispose() }
    } else {
        $folder = Join-Path $terminal $file.Replace('.tgz','')
        [void][IO.Directory]::CreateDirectory($folder)
        [string[]]$members = if ($file -eq 'xterm.tgz') { @('package/lib/xterm.js','package/css/xterm.css') } else { @('package/lib/addon-fit.js') }
        & tar.exe -xf $archive -C $folder @members package/LICENSE
        if($LASTEXITCODE -ne 0){throw "Unpack failed: $file"}
        $opts += "/resource:$folder\package\LICENSE,Terminal.$file.LICENSE"
        foreach ($member in $members) {
            $name = Split-Path $member -Leaf
            $opts += "/resource:$(Join-Path $folder $member),Terminal.$name"
        }
    }
}
$opts += "/resource:$source\Terminal\Terminal.html,Terminal.page"

if ($Test) {
    & "$fx\csc.exe" /target:exe /define:TEST /out:bin\Check.exe @refs @opts tests\Check.cs tests\TerminalChecks.cs tests\DeliveryChecks.cs tests\BrowserChecks.cs
} else {
    Add-Type -AssemblyName System.Drawing
    # 从标题栏的圆角蓝底与白色折线绘制各个缩放级别，避免任务栏缩小图标时产生黑边。
    $sizes = @(16,20,24,28,32,40,48,64,96,128,256)
    $frames = [System.Collections.Generic.List[byte[]]]::new()
    foreach ($size in $sizes) {
        $bitmap = [System.Drawing.Bitmap]::new($size,$size)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $shape = [System.Drawing.Drawing2D.GraphicsPath]::new()
        $brush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#0969BD'))
        $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::White,[single]$(if ($size -le 20) {2.35} else {2}))
        $png = [IO.MemoryStream]::new()
        try {
            $graphics.SmoothingMode = 'AntiAlias'
            $graphics.PixelOffsetMode = 'Half'
            $graphics.ScaleTransform($size/26.0,$size/26.0)
            $shape.AddArc(0,0,16,16,180,90)
            $shape.AddArc(10,0,16,16,270,90)
            $shape.AddArc(10,10,16,16,0,90)
            $shape.AddArc(0,10,16,16,90,90)
            $shape.CloseFigure()
            $graphics.FillPath($brush,$shape)
            $pen.StartCap='Round'
            $pen.EndCap='Round'
            $pen.LineJoin='Round'
            $graphics.DrawLines($pen,[System.Drawing.Point[]]@('5,13','9,13','12,7','15,19','18,13','21,13'))
            $bitmap.Save($png,[System.Drawing.Imaging.ImageFormat]::Png)
            $frames.Add($png.ToArray())
        } finally {
            $png.Dispose()
            $pen.Dispose()
            $shape.Dispose()
            $brush.Dispose()
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    }
    $file = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'obj\TaskCenterBlue.ico')))
    try {
        $file.Write([uint16]0)
        $file.Write([uint16]1)
        $file.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($i=0; $i -lt $sizes.Count; $i++) {
            $edge=[byte]($sizes[$i] % 256)
            $file.Write($edge)
            $file.Write($edge)
            $file.Write([uint16]0)
            $file.Write([uint16]1)
            $file.Write([uint16]32)
            $file.Write([uint32]$frames[$i].Length)
            $file.Write([uint32]$offset)
            $offset += $frames[$i].Length
        }
        foreach ($bytes in $frames) { $file.Write($bytes) }
    } finally {
        $file.Dispose()
    }
    & "$fx\csc.exe" /target:winexe /win32icon:obj\TaskCenterBlue.ico /resource:obj\TaskCenterBlue.ico,TaskCenterBlue.ico /out:bin\CodexTaskCenter.exe @refs @opts
}
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
