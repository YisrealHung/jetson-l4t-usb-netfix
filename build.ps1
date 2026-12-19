$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "找不到 csc.exe: $csc"
}

$outExe = Join-Path $PSScriptRoot "JetsonL4TNetFix.exe"
$srcFile = Join-Path $PSScriptRoot "Program.cs"

& $csc /nologo /target:exe /optimize+ /platform:anycpu /utf8output `
    /r:System.dll /r:System.Management.dll `
    /out:$outExe $srcFile

if ($LASTEXITCODE -ne 0) {
    throw "編譯失敗，結束碼 $LASTEXITCODE"
}

Get-Item $outExe | Select-Object Name, Length, LastWriteTime
