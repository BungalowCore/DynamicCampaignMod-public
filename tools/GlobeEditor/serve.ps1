param([int]$Port = 8772,
      [string]$Heightmap = 'F:\SteamLibrary\steamapps\common\Sea Power\Sea Power_Data\StreamingAssets\original\terrain\data\lowres.raw')
# Serves the globe editor's design pages on http://localhost:8772, for looking at only: it writes nothing.
#   /                 this folder's files
#   /data/<file>      the old editor's generated campaign data (tools/CampaignEditor/data)
#   /game/lowres.raw  the game's own heightmap, the globe's terrain
# In the finished editor the mod itself answers these, from the running game.
$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add("http://localhost:$Port/")
$listener.Start()
$types = @{ '.html' = 'text/html; charset=utf-8'; '.js' = 'text/javascript; charset=utf-8'; '.css' = 'text/css; charset=utf-8'; '.json' = 'application/json; charset=utf-8'; '.raw' = 'application/octet-stream' }
$data = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\CampaignEditor\data'))

while ($listener.IsListening) {
    $context = $listener.GetContext()
    try {
        $path = [Uri]::UnescapeDataString($context.Request.Url.AbsolutePath)
        $file = $null
        $keep = $false
        if ($path -eq '/game/lowres.raw') {
            $file = $Heightmap
            $keep = $true
        } elseif ($path.StartsWith('/data/')) {
            $file = [IO.Path]::GetFullPath((Join-Path $data $path.Substring(6)))
            if (-not $file.StartsWith($data)) { $file = $null }
        } else {
            $name = $path.TrimStart('/')
            if ($name -eq '') { $name = 'index.html' }
            $file = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot $name))
            if (-not $file.StartsWith($PSScriptRoot)) { $file = $null }
        }
        if ($file -and (Test-Path -LiteralPath $file -PathType Leaf)) {
            $bytes = [IO.File]::ReadAllBytes($file)
            $context.Response.ContentType = $types[[IO.Path]::GetExtension($file)]
            $context.Response.Headers.Add('Cache-Control', $(if ($keep) { 'max-age=86400' } else { 'no-store' }))
            $context.Response.ContentLength64 = $bytes.Length
            $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
        } else {
            $context.Response.StatusCode = 404
        }
    } catch {
        try { $context.Response.StatusCode = 500 } catch { }
    } finally {
        try { $context.Response.Close() } catch { }
    }
}
