#Requires -Version 5.1
<#
    Hook Notification de Claude Code pour VSCode Tabs.

    Depose un fichier temoin que l'application lit pour afficher la pastille rouge
    "action attendue" sur l'onglet du projet concerne.

    Necessaire uniquement pour les demandes de permission: elles n'ecrivent rien dans
    le transcript tant qu'elles ne sont pas tranchees, donc l'application ne peut pas
    les deviner seule. Les questions posees via un outil (AskUserQuestion, ExitPlanMode)
    sont detectees sans ce hook.

    Le temoin est consomme par l'application des que le transcript du projet avance,
    c'est a dire des que la question a ete tranchee. Rien a nettoyer.

    Installation: voir la section "Waiting for you" du README.
#>

$ErrorActionPreference = 'SilentlyContinue'

$project = $env:CLAUDE_PROJECT_DIR

if (-not $project) {
    # Repli: le hook recoit aussi son contexte en JSON sur l'entree standard.
    $payload = [Console]::In.ReadToEnd()
    if ($payload) {
        try { $project = ($payload | ConvertFrom-Json).cwd } catch { }
    }
}

if (-not $project) { exit 0 }

# Meme encodage que les dossiers de session Claude Code: tout ce qui n'est pas
# alphanumerique devient un tiret.
$slug = [regex]::Replace($project, '[^A-Za-z0-9]', '-')

$directory = Join-Path $env:LOCALAPPDATA 'VSCodeTabs\waiting'
New-Item -ItemType Directory -Force -Path $directory | Out-Null
Set-Content -LiteralPath (Join-Path $directory "$slug.waiting") -Value '' -Encoding Ascii

exit 0
