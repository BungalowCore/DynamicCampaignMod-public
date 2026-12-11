param([int]$Port = 8770)
# Serves the campaign editor on http://localhost:8770 and carries messages between the page and an agent:
#   page:   POST /api/sync     its state (or nothing, unchanged); answered with the commands waiting for it
#           POST /api/results  what those commands did, {"id": ..., "results": [...]}
#           POST /api/new      a request from the New campaign box, kept in drafts/requests for new-campaign.ps1
#   agent:  GET  /api/state    the page's last state, how long ago it spoke, and the new campaigns waiting
#           POST /api/do       {"id": ..., "commands": [...]}, queued for the page
#           GET  /api/result?id=...   the results, once there are any
# It listens on localhost only, and writes to disk only in drafts/requests. -Port gives a second, separate copy for testing: its page keeps its own quicksaves.
$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add("http://localhost:$Port/")
$listener.Start()
$types = @{ '.html' = 'text/html; charset=utf-8'; '.js' = 'text/javascript; charset=utf-8'; '.json' = 'application/json; charset=utf-8' }
$utf8 = [Text.UTF8Encoding]::new($false)
$state = 'null'
$spoke = $null
$queue = [Collections.Generic.List[string]]::new()
$results = @{}

function Reply($context, [string]$text, [string]$type = 'application/json; charset=utf-8') {
    $bytes = $utf8.GetBytes($text)
    $context.Response.ContentType = $type
    $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
}

while ($listener.IsListening) {
    $context = $listener.GetContext()
    try {
        $request = $context.Request
        $path = [Uri]::UnescapeDataString($request.Url.AbsolutePath)
        $body = ''
        if ($request.HasEntityBody) {
            $reader = [IO.StreamReader]::new($request.InputStream, $utf8)
            $body = $reader.ReadToEnd()
            $reader.Dispose()
        }
        if ($path -eq '/api/sync') {
            $spoke = Get-Date
            if ($body) { $state = $body }
            Reply $context ('{"commands":[' + ($queue -join ',') + '],"needState":' + $(if ($state -eq 'null') { 'true' } else { 'false' }) + '}')
            $queue.Clear()
        } elseif ($path -eq '/api/results') {
            $id = ($body | ConvertFrom-Json).id
            $results[[string]$id] = $body
            Reply $context '{}'
        } elseif ($path -eq '/api/state') {
            $age = if ($spoke) { [int]((Get-Date) - $spoke).TotalSeconds } else { -1 }
            $waiting = @(Get-ChildItem (Join-Path $PSScriptRoot 'drafts\requests') -Filter *.json -ErrorAction SilentlyContinue | ForEach-Object { '"' + $_.BaseName + '"' }) -join ','
            Reply $context ('{"secondsSincePageSpoke":' + $age + ',"newCampaigns":[' + $waiting + '],"page":' + $state + '}')
        } elseif ($path -eq '/api/new') {
            $folder = ($body | ConvertFrom-Json).folder
            if ($folder -notmatch '^[A-Za-z0-9_-]+$') { $context.Response.StatusCode = 400 } else {
                $requests = Join-Path $PSScriptRoot 'drafts\requests'
                [void][IO.Directory]::CreateDirectory($requests)
                [IO.File]::WriteAllText((Join-Path $requests "$folder.json"), $body, $utf8)
                Reply $context '{}'
            }
        } elseif ($path -eq '/api/do') {
            $queue.Add($body)
            Reply $context '{}'
        } elseif ($path -eq '/api/result') {
            $id = $request.QueryString['id']
            if ($results.ContainsKey($id)) {
                Reply $context $results[$id]
                $results.Remove($id)
            } else {
                Reply $context 'null'
            }
        } else {
            $name = $path.TrimStart('/')
            if ($name -eq '') { $name = 'index.html' }
            $file = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot $name))
            if ($file.StartsWith($PSScriptRoot) -and (Test-Path $file -PathType Leaf)) {
                $bytes = [IO.File]::ReadAllBytes($file)
                $context.Response.ContentType = $types[[IO.Path]::GetExtension($file)]
                $context.Response.Headers.Add('Cache-Control', 'no-store')
                $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            } else {
                $context.Response.StatusCode = 404
            }
        }
    } catch {
        $context.Response.StatusCode = 500
    }
    $context.Response.Close()
}
