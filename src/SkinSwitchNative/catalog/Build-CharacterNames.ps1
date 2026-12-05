param(
    [Parameter(Mandatory)][string]$ExcelDirectory,
    [Parameter(Mandatory)][string]$EnglishTextMap,
    [Parameter(Mandatory)][string]$OwnerGraph
)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
function Read-Table($path) { Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable }
$english = Read-Table $EnglishTextMap
$namesById = @{}
$namesByOwner = @{}
foreach ($avatar in (Read-Table (Join-Path $ExcelDirectory 'AvatarExcelConfigData.json'))) {
    if ($avatar.id -lt 10000000 -or $avatar.id -ge 10000900 -or !$avatar.iconName) { continue }
    $name = $english[[string]$avatar.nameTextMapHash]
    if (!$name) { throw "Missing English name for $($avatar.iconName)" }
    $namesById[$avatar.id] = $name
    $namesByOwner[$avatar.iconName.Replace('UI_AvatarIcon_', '')] = $name
}
foreach ($outfit in (Read-Table (Join-Path $ExcelDirectory 'AvatarCostumeExcelConfigData.json'))) {
    if ($outfit.jsonName -and $namesById[$outfit.characterId]) {
        $namesByOwner[$outfit.jsonName.Split('_')[-1]] = $namesById[$outfit.characterId]
    }
}
$owners = Read-Table $OwnerGraph
$slots = @((Read-Table "$project/targets.json").Targets) + @((Read-Table "$project/characters.json").Slots) + @((Read-Table "$project/materials.json").Slots)
foreach ($form in (Read-Table "$project/form-variants.json")) { $slots += @($form.Donors | ForEach-Object { $_.Host }) }
$overrides = [ordered]@{}
foreach ($group in ($slots | Group-Object { $_.Character } | Sort-Object Name)) {
    $name = $namesByOwner[$group.Name]
    if (!$name) {
        # An export can use a costume nickname. Resolve it through resources owned by a single character.
        $matches = @(foreach ($slot in $group.Group) {
            $labels = @($owners[[string]$slot.Streaming[1]] | Where-Object { $_ } | ForEach-Object { $namesByOwner[$_.Split('#')[0]] } | Sort-Object -Unique)
            if ($labels.Count -eq 1 -and $labels[0]) { $labels[0] }
        })
        $unique = @($matches | Sort-Object -Unique)
        if ($unique.Count -eq 1) { $name = $unique[0] }
    }
    if ($name -and $name -cne ($group.Name -creplace '(?<=[a-z])(?=[A-Z])',' ')) { $overrides[$group.Name] = $name }
}
$overrides | ConvertTo-Json | Set-Content -LiteralPath "$project/character-names.json" -Encoding utf8NoBOM
