param([string]$Request)
# Makes a draft campaign from the editor's New campaign box: the draft's folder, its land bake when it needs one, and the page's data. The draft stays in
# tools/CampaignEditor/drafts until it is implemented: nothing here touches the mod. No request named: the oldest in drafts/requests.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$repo = (Resolve-Path (Join-Path $here '..\..')).Path
$requests = Join-Path $here 'drafts\requests'
if (-not $Request) {
    $first = Get-ChildItem $requests -Filter *.json -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -First 1
    if (-not $first) { throw 'No request waiting.' }
    $Request = $first.FullName
}
$borders = Join-Path $repo 'mod\editor\world\ne_50m_admin_0_countries.shp'
function Tool([string]$project, [string[]]$arguments) {
    $ErrorActionPreference = 'Continue'     # (A tool's own stderr is read below, not thrown at the first line.)
    $out = & dotnet run --project (Join-Path $repo "tools\$project") -c Release -- @arguments 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ -notmatch ': warning ' }
    if ($LASTEXITCODE -ne 0) { $out | Select-Object -First 6 | Write-Host; throw "$project failed: the request stays in drafts/requests." }
    return $out
}
$made = Tool 'EditorExport' @('--new', $Request)
$folder = $made | Where-Object { Test-Path $_ -PathType Container } | Select-Object -Last 1
if (-not $folder) { $made | Write-Host; throw 'No draft was made.' }
Write-Host "Draft: $folder"
if ($made -contains 'BAKE') {
    if (-not (Test-Path $borders)) { throw "The borders file is missing: $borders" }
    Tool 'LandBake' @($folder) | Where-Object { $_ -match 'cells:|baked and written|bases on neutral|key cities in no cell' } | Write-Host
    Tool 'SectorBake' @($folder) | Where-Object { $_ -match 'baked in|nothing baked' } | Write-Host
}
Tool 'EditorExport' @($folder) | Write-Host
Move-Item -Force $Request ($Request + '.done')
Write-Host 'Done: reload the editor page.'
