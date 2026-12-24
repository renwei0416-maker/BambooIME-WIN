[CmdletBinding()]
param(
  [Parameter(Mandatory = $true)]
  [string]$Tip,

  [switch]$Uninstall,

  [switch]$Library
)

$ErrorActionPreference = 'Stop'

function Get-LanguageId([object]$Language) {
  try {
    return ([Globalization.CultureInfo]::GetCultureInfo(
        $Language.LanguageTag).LCID).ToString('X4')
  } catch {
    return $null
  }
}

# Return codes: 0 unchanged, 1 changed, 2 target language absent.
function Update-WeaselLanguageList(
  [System.Collections.IEnumerable]$LanguageList,
  [string]$ProfileTip,
  [switch]$Remove,
  [string[]]$LegacyLayouts = @()) {
  $changed = $false
  $profileLanguageId, $profileGuid = $ProfileTip -split ':', 2

  if (-not $Remove) {
    $target = @($LanguageList | Where-Object {
        (Get-LanguageId $_) -ieq $profileLanguageId
      }) | Select-Object -First 1
    if ($null -eq $target) {
      return 2
    }
  }

  foreach ($language in $LanguageList) {
    $remaining = @()
    foreach ($tip in $language.InputMethodTips) {
      $id = $tip.Substring($tip.IndexOf(':') + 1)
      if ($Remove -and ($id -ieq $profileGuid -or $LegacyLayouts -icontains $id)) {
        continue
      }
      if (-not $Remove -and $LegacyLayouts -icontains $id) {
        $tip = $tip.Substring(0, $tip.IndexOf(':') + 1) + $profileGuid
        $id = $profileGuid
      }
      if ($id -ieq $profileGuid -and $remaining -icontains $tip) {
        continue
      }
      $remaining += $tip
    }
    if (($remaining -join ',') -cne ($language.InputMethodTips -join ',')) {
      $language.InputMethodTips.Clear()
      foreach ($tip in $remaining) {
        [void]$language.InputMethodTips.Add($tip)
      }
      $changed = $true
    }
  }

  if (-not $Remove -and $target.InputMethodTips -inotcontains $ProfileTip) {
    [void]$target.InputMethodTips.Add($ProfileTip)
    $changed = $true
  }
  return [int]$changed
}

if ($Library) {
  return
}

# BambooIME shares the Windows input stack with upstream Weasel. Never scan or
# migrate legacy weasel.ime layouts here: those belong to other installed
# input methods. Only add or remove the Tip that belongs to our own GUID.
$languageList = Get-WinUserLanguageList
$result = Update-WeaselLanguageList $languageList $Tip `
  -Remove:$Uninstall
if ($result -eq 2) {
  exit 2
}
if ($result) {
  Set-WinUserLanguageList -LanguageList $languageList -Force
}

# Do not migrate or remove legacy Weasel IMM layouts.
exit 0
