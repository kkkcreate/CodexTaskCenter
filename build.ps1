param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\System.Speech.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll') | ForEach-Object { '/reference:' + (Join-Path $fx $_) }
$opts = @('/nologo','/optimize+','/platform:x64','/codepage:65001','/reference:System.Web.Extensions.dll','/reference:System.Security.dll','Preferences.cs','Profiles.cs','Presets.cs','InlinePrompt.cs','/resource:Panel.xaml,Panel.xaml','/resource:JiraBoard.xaml,JiraBoard.xaml','/resource:Chat.xaml,Chat.xaml','Store.cs','Panel.cs','PermissionBridge.cs','Jira.cs','JiraBoard.cs','JiraActions.cs','JiraPickers.cs','IssueFilter.cs','JiraSort.cs','IssueEditor.cs','RichEditor.cs','JiraRich.cs','JiraFiles.cs','JiraActivity.cs','JiraPeople.cs','IssueLayout.cs','Workspaces.cs','WorkspaceLifecycle.cs','GitAgent.cs','Terminal.cs','Steps.cs','Models.cs','FilePane.cs','ChatImages.cs','TurnSettings.cs','SharedServer.cs','Conversation.cs','ChatView.cs','Composer.cs','SearchPicker.cs','Transcript.cs')
if ($Test) {
    & "$fx\csc.exe" /target:exe /define:TEST /out:Check.exe @refs @opts Check.cs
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
    $file = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'TaskCenterBlue.ico')))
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
    & "$fx\csc.exe" /target:winexe /win32icon:TaskCenterBlue.ico /resource:TaskCenterBlue.ico /out:CodexTaskCenter.exe @refs @opts Main.cs
}
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
