# VSCode Tabs

Regroupe toutes les fenêtres VSCode ouvertes dans une seule fenêtre à onglets, façon Chrome.
Windows uniquement.

Ce n'est pas une extension VSCode. C'est une application hôte qui amarre les vraies fenêtres
VSCode dans sa propre fenêtre. Chaque projet garde donc son extension host, ses terminaux, son
debugger et ses settings: isolation totale, changement d'onglet instantané, aucun rechargement.

## Ce que ça fait

- Capture automatique de toutes les fenêtres VSCode au démarrage, et de chaque nouvelle fenêtre ouverte ensuite.
- Une seule entrée dans la barre des tâches au lieu d'une par projet.
- Barre d'onglets en haut, qui sert aussi de barre de titre (glisser pour déplacer, double clic pour agrandir, Aero Snap fonctionnel).
- Nom du projet extrait du titre VSCode (`index.ts - mon-projet - Visual Studio Code` donne `mon-projet`).
- **Pastilles d'activité Claude Code** sur les onglets, voir plus bas.
- **Couleur par onglet** au clic droit, mémorisée par projet.
- Réordonner les onglets par glisser-déposer.
- `+` lance directement une nouvelle instance VSCode, capturée dans la foulée.
- Clic milieu ou croix pour fermer, clic droit pour détacher un projet en fenêtre indépendante.
- Raccourcis globaux `Ctrl+Alt+PagePrec` et `Ctrl+Alt+PageSuiv` pour changer d'onglet.
- À la fermeture, toutes les fenêtres sont rendues au bureau avec leurs styles et leur position d'origine.

## Pastilles Claude Code

Si tu utilises l'extension Claude Code dans VSCode, chaque onglet affiche l'état de Claude
pour ce projet:

- **Cercle bleu qui tourne**: Claude réfléchit ou exécute un outil dans cet onglet.
- **Pastille orange**: Claude a fini son tour et tu n'as pas encore regardé. Elle n'apparaît
  que sur les onglets inactifs, et disparaît dès que tu cliques sur l'onglet.

Aucune configuration n'est nécessaire. Claude Code écrit une ligne JSON dans
`~/.claude/projects/<slug>/<session>.jsonl` à chaque étape (réflexion, appel d'outil, résultat,
réponse). L'application surveille ce dossier et croise deux signaux:

- la fraîcheur des écritures, qui dit si quelque chose tourne en ce moment,
- la fin du transcript, qui dit si le tour est terminé (dernier message assistant purement
  textuel) ou en cours (bloc `thinking`, `tool_use` ou `tool_result`).

La correspondance entre un onglet et un dossier de session se fait sur le nom du projet, encodé
comme Claude Code encode ses chemins. Voir [ProjectSlug.cs](src/VSCodeTabs/Core/ProjectSlug.cs).

## Compiler et lancer

Prérequis: SDK .NET 9 ou plus.

```powershell
.\run.ps1
```

Ou à la main:

```powershell
dotnet run --project src\VSCodeTabs\VSCodeTabs.csproj -c Release
```

Pour un exécutable autonome à poser où tu veux:

```powershell
.\run.ps1 -Publish
```

Le test d'intégration vérifie l'amarrage sur des fenêtres qu'il crée lui-même, sans toucher
aux tiennes:

```powershell
dotnet run --project tests\DockSmokeTest\DockSmokeTest.csproj -c Release
```

## Modes d'amarrage

| Mode | Ce qu'il fait | Pour qui |
| --- | --- | --- |
| `owned` (défaut) | La fenêtre reste top-level, l'hôte en devient le propriétaire. Elle flotte toujours au-dessus de lui, sort de la barre des tâches, et sa position est pilotée par l'hôte. | VSCode et toute application Chromium |
| `child` | La fenêtre devient un vrai enfant du conteneur (`SetParent`). Suivi au pixel pendant les déplacements et clipping automatique. | Applications Win32 classiques |

Le mode `owned` est le défaut pour une raison précise. Chromium construit ses fenêtres sans
cadre en **gardant** `WS_CAPTION` et `WS_THICKFRAME`, puis en annulant le cadre dans
`WM_NCCALCSIZE`. Lui retirer ces styles pour en faire une fenêtre enfant casse son modèle de
cadre et sa composition DirectComposition: les menus File/Edit et les overlays se retrouvent
rendus derrière le contenu de l'éditeur. Le mode `owned` ne touche à aucun style de cadre.

## Configuration

Optionnelle, dans un `settings.json` posé à côté de l'exécutable. Le fichier est aussi écrit
automatiquement pour mémoriser la géométrie de la fenêtre et les couleurs d'onglets.

| Clé | Défaut | Rôle |
| --- | --- | --- |
| `DockMode` | `owned` | Mode d'amarrage, voir ci-dessus |
| `ProcessNames` | `Code`, `Code - Insiders`, `VSCodium`, `Cursor`, `Windsurf`, `Trae` | Processus capturés |
| `WindowClassPrefixes` | `Chrome_WidgetWin` | Classes de fenêtre acceptées |
| `TitleSuffixes` | `Visual Studio Code`, ... | Suffixes retirés du titre pour nommer l'onglet |
| `AutoCapture` | `true` | Capture les nouvelles fenêtres à la volée |
| `ClaudeIndicators` | `true` | Pastilles d'activité Claude Code |
| `ClaudeBusyWindowMs` | `5000` | Délai sans écriture au-delà duquel Claude est considéré inactif |
| `TabColors` | `{}` | Couleur par projet, en hexadécimal |
| `TabStripHeight` | `36` | Hauteur de la barre d'onglets |
| `MaxTabWidth` | `240` | Largeur max d'un onglet |
| `ContentPadding` | `0` | Marge autour de la fenêtre amarrée |
| `PollIntervalMs` | `1500` | Filet de sécurité qui resynchronise l'état |
| `NewWindowCommand` | `code` | Commande du bouton `+` |
| `GlobalHotkeys` | `true` | Raccourcis globaux de changement d'onglet |

Exemple pour n'attraper que Cursor:

```json
{
  "ProcessNames": ["Cursor"],
  "TitleSuffixes": ["Cursor"],
  "TabStripHeight": 34
}
```

## Limites connues

- **Windows uniquement.** Sur macOS, `"window.nativeTabs": true` dans VSCode fait déjà le travail nativement.
- **Niveau de privilèges.** Si VSCode tourne en administrateur et pas VSCode Tabs, la capture échoue (l'application le signale). Lance les deux au même niveau.
- **Ne jamais tuer le processus de force.** La fermeture normale détache tout, et des garde-fous rattrapent les crashs et les exceptions non gérées. Un `Stop-Process -Force` en mode `child` fermerait les VSCode capturées.
- **Déplacement de la fenêtre hôte.** En mode `owned`, la fenêtre amarrée est repositionnée à chaque déplacement de l'hôte. Le suivi est bon mais pas au pixel près pendant un glissement rapide.
- **Ambiguïté des noms de projet.** Claude Code remplace espaces et séparateurs de chemin par le même tiret. Un projet nommé `poker` peut donc correspondre au slug de `runout poker`. En cas de conflit, l'onglet au nom le plus long gagne.
- **Multi-écran.** Une fenêtre amarrée suit l'hôte. Pour poser un projet sur un autre écran, détache-le en fenêtre séparée par clic droit.

## Architecture

```
src/VSCodeTabs/
  Program.cs                  Point d'entrée, instance unique, filets de sécurité
  Native/
    Win32.cs                  Interop: styles, propriétaire, SetWindowPos, hooks, hotkeys
    WinEventHook.cs           Écoute création / destruction / renommage de fenêtres
  Core/
    AppSettings.cs            Configuration + persistance
    TrackedWindow.cs          État d'origine d'une fenêtre capturée, parsing du titre
    WindowScanner.cs          Détection des fenêtres d'éditeur
    WindowDock.cs             Amarrage, restitution, géométrie, focus cross-process
    ProjectSlug.cs            Encodage des chemins à la manière de Claude Code
    ClaudeActivityMonitor.cs  Lecture des transcripts de session
  UI/
    Theme.cs                  Palette Dark Modern de VSCode
    TabStrip.cs               Barre d'onglets dessinée à la main, fait office de barre de titre
    HostPanel.cs              Conteneur des fenêtres amarrées
    DarkMenu.cs               Rendu sombre du menu contextuel
    MainForm.cs               Orchestration, fenêtre sans bordure, hit-testing, hotkeys
tests/DockSmokeTest/
  Program.cs                  Test d'intégration des deux modes d'amarrage
```

Le point critique est [WindowDock.cs](src/VSCodeTabs/Core/WindowDock.cs): il sauvegarde styles,
propriétaire, parent et `WINDOWPLACEMENT` avant toute modification, pour pouvoir rendre chaque
fenêtre exactement dans l'état où elle a été prise.

## Licence

MIT, voir [LICENSE](LICENSE).
