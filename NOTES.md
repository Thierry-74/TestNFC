# TestNFC — notes

## État (2026-12-17)
Prototype Unity (6000.3.10f1) de lecture/écriture NFC sur **iOS uniquement**.

- `Assets/Plugins/iOS/NFCPlugin.mm` : plugin natif CoreNFC (lecture de tags, écriture d'une valeur 0-254 sur NTAG213).
- `Assets/Scripts/NFCManager.cs` : singleton C# qui fait le lien avec le plugin (événements `OnTagDetected`, `OnWriteSuccess`, `OnError`…). Dans l'éditeur et hors iOS, le scan et l'écriture sont simulés.
- `Assets/Scripts/CardDeck.cs` : traduit une valeur de 0 à 31 en carte d'un jeu de Belote de 32 cartes (couleur = valeur / 8, rang = valeur % 8).
- `Assets/Scripts/NFCUIController.cs` / `NFCSceneBootstrap.cs` : interface de test (scan, JOUER, arrêt, écriture, affichage de la carte lue).
- `Assets/Scripts/TableTurnController.cs` : simulation de tour de table (bouton JOUER), prototype pour la future intégration dans le jeu Coinche. Affiche « À Nord de jouer », attend la carte, bip + vibration, affiche la carte et le temps, passe au joueur suivant (Nord → Ouest → Sud → Est). Une donne = 32 cartes (8 plis), statistiques de temps à la fin. Aucun contrôle de jeu (doublons, cartes inconnues) : le proto valide seulement le comportement NFC, toute lecture fait passer au joueur suivant.
- `Assets/Editor/NFCPostBuildProcessor.cs` : ajoute les entitlements NFC au projet Xcode et vide `PROVISIONING_PROFILE` pour éviter un conflit de signature.

Le build iOS se fait sur le Mac (dossier `Build/`, ignoré par Git).

## Décisions / pièges
- Pas de polling FeliCa (`NFCPollingISO18092`) : il exige un entitlement supplémentaire et provoquait l'erreur code 2.
- La session NFC est invalidée dès la fin de la lecture ou de l'écriture, pour réduire la latence.
- Le GameObject doit s'appeler exactement `NFCManager` (cible de `UnitySendMessage`).
- **Lecture continue** (tour de table) : une seule session NFC pour toute la donne. Après chaque lecture, le plugin appelle `restartPolling` au lieu de fermer la session ; la feuille iOS reste ouverte et affiche « À Ouest de jouer » (`SetAlertMessage`). Après chaque lecture, le plugin attend que la carte quitte le champ (READ toutes les 100 ms jusqu'à l'erreur) avant `restartPolling` : un passage = une lecture, et la même carte peut être rescannée après avoir été retirée.
- **Piège** : la feuille NFC rend l'app « inactive », et Unity met alors son moteur en pause (`applicationWillResignActive`). En lecture continue, le plugin relance Unity (`UnityPause(0)`), sinon les cartes lues ne sont jamais traitées.
- Build : `Assets/Editor/BuildiOS.cs` génère le projet Xcode en mode batch (mode « Append »). Ensuite `xcodebuild` avec l'équipe de signature, puis `devicectl` pour installer sur l'iPhone.
- Lecture partielle (puce détectée mais carte retirée avant la lecture de la page 4) : en lecture continue, une nouvelle tentative, puis la lecture est abandonnée sans rien envoyer au jeu, et le polling reprend.
- iOS ferme une session au bout d'environ 60 s : `OnSessionTimedOut`, et le tour de table la rouvre aussitôt. « Annuler » sur la feuille iOS arrête la partie.
- La feuille NFC couvre le bas de l'écran pendant la partie : l'essentiel de l'UI de jeu est dans la moitié haute.
- Bip et vibration : le bip est un `AVAudioPlayer` natif en catégorie audio `Playback` (sort sur le haut-parleur même en mode silencieux, et pendant que la feuille NFC est ouverte : le son Unity, lui, est coupé). Vibration via les sons système 1519 / 1521. Dans l'éditeur, bip Unity généré par code.
- Deux bips : aigu (1760 Hz) si la carte est reconnue, grave (220 Hz) et triple vibration sinon. « Non reconnue » = valeur hors 0-31 (le tour avance quand même) ou lecture incomplète abandonnée (le tour n'avance pas, il faut représenter la carte).

## Historique récent
- 2026-12-17 : correction du message de scan tronqué ; la simulation compile maintenant aussi hors éditeur et hors iOS (ex. Android).
- 2026-12-17 : ajout du bouton JOUER et de la simulation de tour de table en lecture continue. Le C# compile (Unity en mode batch) et le plugin passe `clang -fsyntax-only` ; pas encore testé sur iPhone.

- 2026-12-17 : tour de table testé sur iPhone 13 Pro Max avec de vraies cartes : lecture continue, bips sur haut-parleur, relecture de la même carte et abandon des lectures incomplètes OK (24 lectures, 4 lectures incomplètes abandonnées sur l'essai).

## Prochaines étapes
- Mesurer plus finement la vitesse de jeu (stats de fin de donne) et décider si les traces `NSLog` de diagnostic du plugin restent.
- Encoder les 32 cartes (valeurs 0 à 31) avec « Écrire sur carte ».
- Ensuite : vrai ordre de jeu (le gagnant du pli commence), puis intégration dans Coinche.
