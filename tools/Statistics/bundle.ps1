# Packs the statistics page and all its data into one HTML file that opens from disk by double-click, with no server.
# Usage: powershell -File bundle.ps1 -Site <folder with index.html and the .json files> -Out <file.html>
# Each data file is gzipped and embedded as base64 text; a small shim answers the page's fetch() calls from those blocks.
param(
    [Parameter(Mandatory = $true)][string]$Site,
    [Parameter(Mandatory = $true)][string]$Out
)
$ErrorActionPreference = 'Stop'
$utf8 = New-Object System.Text.UTF8Encoding($false)

$html = [IO.File]::ReadAllText((Join-Path $Site 'index.html'), $utf8)

# The page's own scripts go inline; the shim comes just before the first of them.
$shim = @'
<script>
/* One-file build: the data sits in this file, gzipped, one block per data file. */
(() => {
  const real = window.fetch ? window.fetch.bind(window) : null;
  window.fetch = (url, opts) => {
    const el = typeof url === 'string' ? document.getElementById('data:' + url) : null;
    if (!el) return real ? real(url, opts) : Promise.reject(new Error('No fetch for ' + url));
    const b = atob(el.textContent), a = new Uint8Array(b.length);
    for (let i = 0; i < b.length; i++) a[i] = b.charCodeAt(i);
    const body = new Blob([a]).stream().pipeThrough(new DecompressionStream('gzip'));
    return Promise.resolve(new Response(body, { status: 200, headers: { 'Content-Type': 'application/json' } }));
  };
})();
</script>
'@

$first = $true
foreach ($m in [regex]::Matches($html, '<script src="([\w.-]+\.js)"></script>')) {
    $name = $m.Groups[1].Value
    $js = [IO.File]::ReadAllText((Join-Path $Site $name), $utf8).Replace('</script', '<\/script')
    $inline = "<script>`n/* $name */`n$js`n</script>"
    if ($first) { $inline = "@@DATA@@`n$shim`n$inline"; $first = $false }
    $html = $html.Replace($m.Value, $inline)
}
if ($first) { throw 'No script tags found in index.html' }

$cut = $html.IndexOf('@@DATA@@')
$head = $html.Substring(0, $cut)
$tail = $html.Substring($cut + '@@DATA@@'.Length)

$w = New-Object IO.StreamWriter($Out, $false, $utf8)
try {
    $w.Write("<!doctype html>`n<html lang=`"en`">`n<meta charset=`"utf-8`">`n<meta name=`"viewport`" content=`"width=device-width, initial-scale=1`">`n")
    $w.Write($head)
    $count = 0; $raw = 0L; $packed = 0L
    # (The data files sit in one folder a set of runs: the block's id is the path the page asks for, "set/file.json".)
    $root = (Resolve-Path $Site).Path.TrimEnd('\')
    foreach ($f in Get-ChildItem $Site -Filter *.json -Recurse | Sort-Object FullName) {
        $rel = $f.FullName.Substring($root.Length + 1).Replace('\', '/')
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        $ms = New-Object IO.MemoryStream
        $gz = New-Object IO.Compression.GZipStream($ms, [IO.Compression.CompressionLevel]::Optimal)
        $gz.Write($bytes, 0, $bytes.Length); $gz.Dispose()
        $zip = $ms.ToArray()
        $w.Write("<script type=`"application/gzip`" id=`"data:$rel`">")
        $w.Write([Convert]::ToBase64String($zip))
        $w.Write("</script>`n")
        $count++; $raw += $bytes.Length; $packed += $zip.Length
    }
    $w.Write($tail)
    $w.Write("`n</html>`n")
}
finally { $w.Dispose() }

"{0} data files, {1:N1} MB raw, {2:N1} MB gzipped; {3} is {4:N1} MB" -f $count, ($raw / 1MB), ($packed / 1MB), (Split-Path $Out -Leaf), ((Get-Item $Out).Length / 1MB)
