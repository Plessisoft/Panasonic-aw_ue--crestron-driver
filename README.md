# Panasonic AW-UE Crestron driver

Bibliothèque SIMPL# pour piloter les caméras PTZ Panasonic depuis un processeur Crestron série 4, en IP ou en RS-422. Un driver par modèle, à partir d'une base commune.

*SIMPL# library to control Panasonic PTZ AW-UE cameras from Crestron 4-Series processors, over IP or RS-422. Tested models and timings: [COMPATIBILITY.md](COMPATIBILITY.md).*

> **État : à valider.** Essayée sur une caméra simulée uniquement. Le programme d'exemple n'a pas été compilé avec le SDK Crestron.

Projet indépendant, sans lien avec Panasonic ni Crestron.

Ce n'est pas un « Crestron Driver » au sens du SDK : le SDK V1 n'a pas de type caméra. Les drivers s'utilisent directement dans un programme SIMPL#.

## Drivers

| Modèle | Classe | Pause entre commandes | Noms de presets | Suivi automatique |
|---|---|---|---|---|
| AW-UE4 | `AwUe4Camera` | 130 ms | non | non |
| AW-UE5 | `AwUe5Camera` | 130 ms | non | cadrage de groupe |
| AW-UE20 | `AwUe20Camera` | 40 ms | non | non |
| AW-UE30 | `AwUe30Camera` | 40 ms | oui | oui |
| AW-UE40 | `AwUe40Camera` | 40 ms | oui | oui |
| AW-UE50 | `AwUe50Camera` | 40 ms | oui | oui |
| AW-UE70 | `AwUe70Camera` | 130 ms | non | non |
| AW-UE80 | `AwUe80Camera` | 40 ms | oui | oui |
| AW-UE100 | `AwUe100Camera` | 40 ms | oui | non |
| AW-UE150 | `AwUe150Camera` | 40 ms | oui | non |
| AW-UE160 | `AwUe160Camera` | 16 ms | oui | oui |

Les lettres après le nom indiquent la couleur (W blanc, K noir) et la zone de vente : une **AW-UE40WEJ** utilise le driver AW-UE40, une AW-UE4WG le driver AW-UE4, une AW-UE5WG le driver AW-UE5.

L'**AW-UE4** et l'**AW-UE5** sont des caméras fixes, qui se recadrent dans l'image :

- pan et tilt demandent d'avoir zoomé ;
- IP uniquement, pas de RS-422 ;
- focus fixe et pas de vitesse de preset : ces fonctions sont refusées par le driver, sans envoi à la caméra ;
- leur spécification ne donne pas de pause entre commandes : 130 ms est une valeur prudente, à confirmer.

L'AW-UE5 cadre aussi un groupe automatiquement : `StartFraming`, `StopFraming`, `SetFramingAutoStart`. `Framing` donne l'état et `DetectedPeople` le nombre de personnes vues.

Les autres valeurs viennent des spécifications Panasonic. Pour l'AW-UE160, le démarrage du suivi reste à confirmer. Chaque driver est un projet du dossier `drivers/`, et plusieurs modèles peuvent servir dans un même programme.

Pour ajouter un modèle ou corriger un temps, modifier `models.json` puis lancer :

```
python tools/build_drivers.py
```

## Utilisation

```csharp
var link = new IpLink("192.168.1.60", "utilisateur", "motdepasse");
var camera = new AwUe50Camera(link);
camera.StateChanged += () => { /* retours */ };
camera.Start(31004);          // port local des notifications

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
| Cadrage de groupe (AW-UE5) | `StartFraming`, `StopFraming`, `SetFramingAutoStart` |
| Mise au point | `SetAutoFocus`, `PushAutoFocus` |
| Tally rouge | `SetTally` |
| Autre commande Panasonic | `Send` |

- En IP, la caméra envoie elle-même ses changements : alimentation, autofocus, tally, suivi, preset atteint (`PresetCompleted`). `NotificationReceived` donne tous les messages, `NotificationsActive` confirme l'abonnement. Une interrogation toutes les 2 s complète, et sert seule en RS-422.
- Un ordre d'arrêt perdu est renvoyé automatiquement.
- Un preset demandé en veille allume la caméra, puis est retenté jusqu'à ce qu'elle soit prête.
- Les noms de presets sont enregistrés dans la caméra : 15 caractères, sans accents.
- Le suivi automatique demande un firmware de septembre 2023 ou plus récent. `TrackingSupported` l'indique, `Tracking` donne l'état : coupé, prêt, suivi en cours ou sujet perdu.
- Le projet `examples/CameraControl` montre un programme complet, avec le RS-422 en commentaire.

## Plusieurs caméras

Créer un objet par caméra, de modèles différents si besoin :

```csharp
var salle = new AwUe50Camera(new IpLink("192.168.1.60", "utilisateur", "motdepasse"));
var scene = new AwUe80Camera(new IpLink("192.168.1.61", "utilisateur", "motdepasse"));
salle.Start(31004);
scene.Start(31004);           // le même port sert à toutes
```

- Chaque caméra a sa file de commandes, son thread, son état et ses presets. Une caméra lente ou débranchée ne bloque pas les autres.
- Des ordres envoyés à plusieurs caméras partent en parallèle, sans synchronisation à l'image près.
- En RS-422, il faut un port série par caméra. Le RMC4 n'en a qu'un.
- Une caméra accepte au plus 5 abonnés aux notifications, tous contrôleurs confondus.

## Temps

Les temps sont en dur dans chaque driver, à partir de `models.json`. La durée d'allumage est de 30 s partout : c'est le maximum annoncé par le manuel de l'AW-UE50, et une valeur provisoire pour les autres. Elle est à remplacer par la mesure.

## Raccorder

**IP** : utiliser l'authentification Digest. Le mode Basic est refusé, car il enverrait le mot de passe en clair. Les commandes ne sont pas chiffrées : garder les caméras sur un réseau AV isolé.

**RS-422** : 9600 bauds, 8N1, sur la prise RJ-45 RS-422 de la caméra. Ne pas la confondre avec la prise LAN.

Brochage de l'AW-UE50 ; vérifier le manuel pour les autres modèles.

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

Le PC doit accepter les connexions entrantes sur le port 31004 pour l'essai des notifications. Le mot de passe est demandé, jamais enregistré. La caméra bouge pendant le test puis revient à sa position. `--power` la met en veille et la rallume. `--preset 100` teste les presets **en écrasant la position du numéro 100** ; son nom est rétabli. `--tracking` teste le suivi, ou le cadrage de groupe : se placer devant la caméra.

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

Le lien vers la spécification Panasonic de chaque modèle est dans `models.json`.

## Contact

[Ouvrir une issue](https://github.com/Plessisoft/Panasonic-aw_ue--crestron-driver/issues), avec le modèle, le firmware et le type de connexion, sans mot de passe.

## Licence

[MIT](LICENSE)
