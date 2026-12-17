# Standard de programmation RAPID (Systemex)

Règles de nommage et de forme du code RAPID écrit par Systemex. Elles s'appliquent de la même façon à tous les projets.

Ce standard part du code de la bibliothèque `sxl` (règle la plus suivie dans le code existant), complété par des décisions d'équipe (décembre 2026).

Le serveur MCP `abb-robotstudio` le transmet à Claude (instructions du serveur et ressource `rapid-standard://systemex`) et `rs_validate_rapid` signale les écarts (section 8).

## 0. Application

- Le code neuf suit ce standard.
- Le code existant est mis au standard dans une étape à part, **sans aucun changement de comportement** : même suite de mouvements, mêmes signaux, mêmes journaux.
- **Noms imposés par l'extérieur** : un nom lu ou appelé par son nom hors du RAPID garde son nom tant que l'extérieur n'est pas modifié en même temps. Exemples :
  - donnée lue ou écrite par une appli FlexPendant, un Dashboard ou un client RWS ;
  - routine d'événement déclarée dans `SYS.cfg` (`POWER_ON`, `STOP`, `RESTART`…) ;
  - nom utilisé par un module fourni par un tiers qu'on ne modifie pas ;
  - nom construit dans une chaîne (`%"nom"%`, `CallByVar`, `GetDataVal`, `SetDataVal`).
- Avant de renommer du code existant : dresser la liste de ces noms, puis renommer par lots (une table « ancien nom → nouveau nom » validée par lot).

## 1. Modules

| Règle | Exemple |
|---|---|
| Modules écrits par Systemex : préfixe `sxl` + PascalCase | `sxlMain`, `sxlInit`, `sxlBG` |
| Modules fournis par un tiers (ABB, autre intégrateur, paquet d'application) : nom d'origine gardé | `LiftKit`, `BASE` |
| Pas de gabarit `X99_` pour les modules : ce format sert seulement aux commandes `Cnn_Nom` (section 2) | |
| En-tête de module obligatoire (section 6) | |

Les routines et les données d'un module tiers qu'on modifie suivent le standard, sauf les noms imposés par l'extérieur (section 0).

## 2. Routines

| Sorte | Règle | Exemple |
|---|---|---|
| PROC | préfixe `pr` + PascalCase | `prWriteToLog`, `prRejectBox` |
| FUNC | préfixe `fc` + PascalCase | `fcCheckTarget`, `fcWaitBox` |
| TRAP | préfixe `tr` + PascalCase | `trCollision`, `trPalletIOUpdate` |
| Commande du cycle ou du mode manuel | `Cnn_Nom`, `nn` = code de tâche (`TSKnnn_`) | `C01_Pick`, `C91_GoHome` |
| Point d'entrée | `main` | |
| Routine utilisée par un seul module | `LOCAL` | |

## 3. Données

Préfixe de type, pour les variables locales, les paramètres et les données de module :

| Type | Préfixe | Exemple |
|---|---|---|
| bool | `b` | `bTimeOut` |
| num, dnum | `n` | `nStation` |
| string | `str` | `strRecipeName` |
| clock | `clk` | `clkCycleTime` |
| robtarget | `rt` | `rtPick` |
| jointtarget | `jt` | `jtPark` |
| wobjdata | `wo` | `woPallet1` |
| tooldata | `t` | `tGripper` |
| speeddata | `v` | `vToPallet` |
| intnum | `int` | `intProductionStatus` |
| autres types (RECORD, loaddata, signaldi, zonedata…) | pas de préfixe | `Box`, `BoxLoad` |

**Noms complets, sans redondance.** Après le préfixe, le nom est le plus complet possible, sans abréviation (`s` → `nStation`, `RcpName` → `strRecipeName`), et sans mot qui répète le préfixe ou le sens (`NrOfLayers` → `nLayers`, `PalletNr` → `nPallet`, `BoxCnt` → `nBoxes`).

**Données de module : préfixe `g_`.** `g_` devant toute donnée déclarée hors d'une routine (`PERS`, `VAR`, `TASK PERS`, `LOCAL` ou non), puis le préfixe de type : `g_nTakenSeq`, `g_strRecipeName`, `g_woPallet1`. Pour un type sans préfixe : `g_` + nom (`g_Box`, `g_WzAtHome`).
- Une donnée déclarée dans une routine (ou un paramètre) n'a jamais `g_`. Règle simple à vérifier : `g_` = déclaré au niveau du module.
- Les constantes n'ont pas `g_` (section 4).
- `g_` + préfixe de type prennent 3 à 5 des 32 caractères permis.

Pas d'autre tiret bas dans les noms de données.

## 4. Constantes

Majuscules avec tirets bas, sans préfixe.

| Sorte | Règle | Exemple |
|---|---|---|
| Codes (alarmes, messages, tâches, énumérations) | `FAMnnn_NOM` | `ALM070_PICK`, `MSG010_PUSH`, `TSK091_HOME` |
| Constantes de réglage | `NOM` | `PUSHER_STROKE`, `STATION_WAIT_MAX` |
| Données de mouvement (robtarget, jointtarget, speeddata, zonedata, tooldata, wobjdata) : exception | préfixe de type en minuscules + PascalCase, sans `g_` (`z` pour zonedata) | `rtHome`, `jtPark`, `vPusher`, `z500` |

L'exception suit le style habituel du RAPID. Une constante de mouvement se distingue d'une donnée de module parce qu'elle n'a pas `g_`.

## 5. Signaux

Préfixe de sorte + PascalCase : `di`, `do`, `gi`, `go` (et `ai`, `ao` pour l'analogique). Exemples : `diBoxMoved`, `doAtHome`, `giMode`, `goRobotMessage`.

Un signal échangé avec un automate garde le nom convenu dans le document d'échange avec l'automaticien.

## 6. En-têtes et commentaires

Commentaires en anglais. En-têtes obligatoires, de module et de routine :

```
    !===============================================================================
    !              Module : sxlMain  (Systemex Library Main)
    !===============================================================================
    ! Description : main loop of the cycle
    ! Tasks       : T_ROB1
    !===============================================================================
```

```
    !===============================================================================
    ! fcWaitBox
    ! Description : waits for a new box at the head of the PLC queue
    ! Parameters  : none
    ! Return      : station of the box (1 to 3)
    ! Signals     : diBoxDataValid, giBoxSeq (read);
    !               goRobotMessage (written)
    !===============================================================================
```

- `Parameters` : un paramètre par ligne, avec son sens (et `INOUT` ou optionnel le cas échéant).
- `Return` : seulement pour une FUNC.
- `Signals` : seulement si la routine lit ou écrit des signaux.

## 7. Limites et forme

- Nom RAPID : 32 caractères au plus.
- Chaîne littérale : 80 caractères au plus (limite du contrôleur).
- Messages de `ErrWrite` en anglais.
- Texte écrit dans un fichier journal du contrôleur : ASCII, sans accents.

## 8. Vérification par le serveur MCP

- `rs_validate_rapid` renvoie, à côté de l'équilibre des blocs, une liste `naming` d'avertissements : préfixes de routine, de donnée et de constante, `g_`, tiret bas, longueur des noms (32) et des chaînes (80), en-têtes de module (`Module`, `Description`) et de routine (`Description`, plus `Parameters` s'il y a des paramètres et `Return` pour une FUNC).
- `checkEioSignals` (code du serveur, utilisé aussi par Jalon) vérifie le préfixe des signaux de `EIO.cfg` selon leur type (`-SignalType`). Ces avertissements ne rendent pas le code invalide (`valid` reste celui de la syntaxe).
- Le validateur ne connaît pas les noms imposés par l'extérieur (section 0) ni les modules tiers : ces avertissements-là sont à ignorer.
- Variable d'environnement `ABB_RAPID_STANDARD` : `systemex` (par défaut) ou `off` (ni instructions, ni ressource, ni avertissements de nommage).

## 9. Fichier de règles partagé avec Jalon

- `docs/rapid-standard.json` porte les valeurs des règles : préfixes, formes des commandes et des constantes, longueurs maximales, préfixes des signaux. Le serveur MCP et Jalon (git-plc) le lisent tous les deux ; Jalon le récupère sur GitHub à l'ouverture.
- `docs/rapid-standard-cases.json` : cas d'essai communs (code et écarts attendus). Les tests des deux outils les jouent, pour qu'ils signalent toujours les mêmes écarts.
- **Modifier le standard** : changer ce document **et** `rapid-standard.json` dans la même PR, augmenter `version` (`1.0` → `1.1`), et ajouter un cas commun pour la règle changée.
- Une valeur changée (préfixe, limite) suffit aux deux outils. Une règle de forme nouvelle demande de changer le code des deux outils ; `schema` n'augmente que si la forme du fichier change.
