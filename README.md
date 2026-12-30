# Panasonic AW-UE Crestron driver

Bibliothèque SIMPL# pour piloter les caméras PTZ Panasonic depuis un processeur Crestron série 4, en IP ou en RS-422. Écrite pour l'**AW-UE50**.

*SIMPL# library to control Panasonic PTZ cameras (AW-UE50) from Crestron 4-Series processors, over IP or RS-422. Tested models and timings: [COMPATIBILITY.md](COMPATIBILITY.md).*

> **État : à valider.** Essayée sur une caméra simulée uniquement. Le programme d'exemple n'a pas été compilé avec le SDK Crestron.

Projet indépendant, sans lien avec Panasonic ni Crestron.

Ce n'est pas un « Crestron Driver » : le SDK V1 n'a pas de type caméra. La bibliothèque s'utilise directement dans un programme SIMPL#.

## Utilisation

```csharp
var link = new IpLink("192.168.1.60", "utilisateur", "motdepasse");
var camera = new PanasonicCamera(CameraModel.AwUe50, link);
camera.StateChanged += () => { /* retours */ };
camera.Start(31004);          // port local des notifications, un par caméra

camera.Move(20, 0);           // à droite, tant que Stop n'est pas appelé
camera.Stop();
camera.RecallPreset(3);
```

| Fonction | Méthode |
|---|---|
| Alimentation | `PowerOn`, `PowerOff` |
| Mouvement, de -49 à 49 | `Move`, `Zoom`, `Focus`, `Stop` |
| Position | `MoveTo`, `ZoomTo`, `Home` |
| Presets, de 1 à 100 | `RecallPreset`, `SavePreset`, `SetPresetSpeed` |
| Noms des presets | `SetPresetName`, `GetPresetName`, `LoadPresetNames`, `ClearPresetName` |
| Suivi automatique | `StartTracking`, `StopTracking`, `SetTrackingMode`, `SetTrackingAutoStart`, `SetTrackingAngle` |
| Mise au point | `SetAutoFocus`, `PushAutoFocus` |
| Tally rouge | `SetTally` |
| Autre commande Panasonic | `Send` |

- En IP, la caméra envoie elle-même ses changements : alimentation, autofocus, tally, suivi, preset atteint (`PresetCompleted`). `NotificationReceived` donne tous les messages, `NotificationsActive` confirme l'abonnement. Une interrogation toutes les 2 s complète, et sert seule en RS-422.
- Un ordre d'arrêt perdu est renvoyé automatiquement.
- Un preset demandé en veille allume la caméra, puis est retenté jusqu'à ce qu'elle soit prête.
- Les noms de presets sont enregistrés dans la caméra : 15 caractères, sans accents.
- Le suivi automatique demande un firmware de septembre 2023 ou plus récent. `TrackingSupported` l'indique, `Tracking` donne l'état : coupé, prêt, suivi en cours ou sujet perdu.
- Le projet `examples/CameraControl` montre un programme complet, avec le RS-422 en commentaire.

## Temps

Les temps sont en dur, par modèle, dans `src/PanasonicPtz/CameraModel.cs`. Pour l'AW-UE50 : 40 ms entre deux commandes (spécification Panasonic) et 30 s d'allumage au plus (manuel, à mesurer).

## Raccorder

**IP** : utiliser l'authentification Digest. Le mode Basic est refusé, car il enverrait le mot de passe en clair. Les commandes ne sont pas chiffrées : garder les caméras sur un réseau AV isolé.

**RS-422** : 9600 bauds, 8N1, sur la prise RJ-45 RS-422 de la caméra. Ne pas la confondre avec la prise LAN.

| Broche AW-UE50 | Signal caméra | Côté Crestron |
|---|---|---|
| 1 | GND | G |
| 3 | RXD- | TX- |
| 4 | TXD- | RX- |
| 5 | TXD+ | RX+ |
| 6 | RXD+ | TX+ |

## Tester une caméra

```
python tools/ptz_test.py --ip 192.168.1.60 --user admin --model AW-UE50 --year 2022 --power
python tools/build_table.py
```

Le PC doit accepter les connexions entrantes sur le port 31004 pour l'essai des notifications. Le mot de passe est demandé, jamais enregistré. La caméra bouge pendant le test puis revient à sa position. `--power` la met en veille et la rallume. `--preset 100` teste les presets **en écrasant la position du numéro 100** ; son nom est rétabli. `--tracking` teste le suivi : se placer devant la caméra.

En RS-422, charger `tools/Rs422Tunnel` dans l'automate, taper `tunnel on <IP du PC>` dans sa console, puis :

```
python tools/ptz_test.py --connection rs422 --ip <IP de l'automate> --model AW-UE50 --year 2022
```

Le premier script écrit dans `results/`, le second met à jour [COMPATIBILITY.md](COMPATIBILITY.md).

## Tests du projet

```
python -m unittest discover tests
```

## Références

- [Spécification d'interface AW-UE80/UE50/UE40](https://eww.pass.panasonic.co.jp/pro-av/support/content/guide/DEF/UE80/AW-UE80UE50UE40_InterfaceSpecification_E.pdf)

## Contact

[Ouvrir une issue](https://github.com/Plessisoft/Panasonic-aw_ue--crestron-driver/issues), avec le modèle, le firmware et le type de connexion, sans mot de passe.

## Licence

[MIT](LICENSE)
