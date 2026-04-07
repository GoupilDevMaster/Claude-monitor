# ClaudeMonitor

Widget WPF qui s'affiche en permanence au premier plan et surveille en temps réel toutes les instances **Claude Code** actives sur la machine.

---

## Fonctionnalités

- **Détection instantanée** des instances via événements WMI — le widget apparaît avant même le premier prompt
- **Scan au démarrage** des instances déjà en cours d'exécution
- **Statut animé** par instance :
  - Vert (respiration) — Claude travaille
  - Jaune (clignotement) — permission ou question en attente
  - Gris — inactif
- **Clic sur une instance** → focus sur le terminal correspondant (remonte et restaure la fenêtre)
- **Bouton refresh** pour relancer la détection manuellement
- **Configuration automatique** des hooks Claude Code au démarrage
- Aucune icône dans la barre des tâches — accessible via l'icône tray
- Log tournant dans `%LOCALAPPDATA%\ClaudeMonitor\process.log` (max 512 KB)

---

## Prérequis

- Windows x64
- [.NET 8 Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- Claude Code installé (`@anthropic-ai/claude-code`)

---

## Installation

1. Télécharger et extraire la dernière release
2. Lancer `ClaudeMonitor.exe`

Au premier lancement, l'app configure automatiquement les hooks dans `~/.claude/settings.json`. Si une section `hooks` existe déjà, elle n'est pas modifiée.

> L'app se lance dans le system tray. Double-clic sur l'icône verte pour afficher/masquer le widget.

---

## Configuration manuelle des hooks

Si vous préférez configurer les hooks vous-même, ajoutez dans `~/.claude/settings.json` :

```json
{
  "hooks": {
    "SessionStart":       [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook" }] }],
    "UserPromptSubmit":   [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook" }] }],
    "PreToolUse":         [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook", "async": true }] }],
    "PermissionRequest":  [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook" }] }],
    "PostToolUse":        [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook", "async": true }] }],
    "PostToolUseFailure": [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook", "async": true }] }],
    "Notification":       [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook" }] }],
    "SubagentStart":      [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook", "async": true }] }],
    "SubagentStop":       [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook", "async": true }] }],
    "Stop":               [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook" }] }],
    "PreCompact":         [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook", "async": true }] }],
    "PostCompact":        [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook", "async": true }] }],
    "SessionEnd":         [{ "hooks": [{ "type": "http", "url": "http://localhost:9731/hook" }] }]
  }
}
```

---

## Endpoints internes

| Endpoint | Description |
|---|---|
| `POST http://localhost:9731/hook` | Réception des événements hooks |
| `GET  http://localhost:9731/state` | État JSON de toutes les instances actives |
| `GET  http://localhost:9731/health` | Santé + nombre d'instances |

---

## Architecture

```
ClaudeMonitor/
├── App.xaml.cs           — Démarrage, tray icon, auto-config hooks
├── HookHub.cs            — Serveur HTTP ASP.NET Core (port 9731)
├── InstanceStore.cs      — État centralisé de toutes les instances
├── ProcessWatcher.cs     — Événements WMI création/suppression node.exe
├── PidResolver.cs        — Lecture du CWD via PEB (NtQueryInformationProcess)
├── WindowFocuser.cs      — Focus terminal via AttachThreadInput + EnumWindows
├── AppLog.cs             — Logger fichier avec rotation automatique
└── ViewModels/
    ├── MainViewModel.cs
    └── InstanceViewModel.cs
```

---

## Compilation

```bash
dotnet publish ClaudeMonitor/ClaudeMonitor.csproj -c Release
```

Prérequis build : .NET 8 SDK, Windows.

---

## Licence

MIT
