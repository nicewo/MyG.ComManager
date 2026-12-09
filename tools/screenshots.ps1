# MyG Com Manager ekran görüntülerini demo veriyle docs\screenshots klasörüne alır.
# Geliştirici aracı: tools\ klasörü CI'da derlenmez, kurulum paketine ve release'e girmez. Hiçbir porta bağlanmaz.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'docs\screenshots'
$bin = Join-Path $env:TEMP 'myg-screenshots\ComManager'

# Gerçek ayarlar (son port, hızlı komutlar, geçmiş) değişmesin diye ayar klasörü yedeklenip geri konur
$data = Join-Path $env:APPDATA 'MYG TECH\ComManager'
$backup = Join-Path $env:TEMP 'myg-screenshots\ComManager-ayar-yedek'
if (Test-Path $backup) { Remove-Item $backup -Recurse -Force }
if (Test-Path $data) { Copy-Item $data $backup -Recurse -Exclude '*.log' }
try {
    $version = (git -C $root describe --tags --abbrev=0 2>$null)
    dotnet build (Join-Path $PSScriptRoot 'Screenshots\Screenshots.csproj') -c Release -o $bin --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Derleme başarısız' }
    & (Join-Path $bin 'MyG.ComManager.Screenshots.exe') $out $version
    if ($LASTEXITCODE -ne 0) { throw 'Ekran görüntüsü alınamadı' }
}
finally {
    if (Test-Path $backup) {
        Get-ChildItem $data -File -Exclude '*.log' -ErrorAction SilentlyContinue | Remove-Item -Force
        Copy-Item (Join-Path $backup '*') $data -Recurse -Force
        Remove-Item $backup -Recurse -Force
    }
}
Write-Host "Ekran görüntüleri: $out"
