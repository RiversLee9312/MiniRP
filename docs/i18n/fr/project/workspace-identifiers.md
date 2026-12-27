<a id="topic-1"></a>

# Identifiants et migration de l’espace de travail

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · [English](../../en/project/workspace-identifiers.md) · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · [Español](../../es/project/workspace-identifiers.md) · **Français** · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

Le noyau attribue des UUID en minuscules aux Preset, Room et Chat. Dans une conversation ordinaire, la Room et le Chat partagent leur UUID. En mode choral, la Room et chaque Chat reçoivent un UUID distinct à leur création. Les extensions récupèrent les identifiants via l’[API Harness](../plugins/harness.md) ou Environment. Noms et étiquettes de rôle servent à l’affichage et à la recherche.

À la première ouverture d’un ancien espace, l’hôte le migre avant d’ouvrir catalogue, sessions et extensions. Il consigne le plan dans `identity-migration.json` puis le marque terminé. Il déplace les fichiers de session et de récupération SQLite, actualise les références connues des branches, sessions de préréglage, mondes, portées, cartes et abonnements, puis reconstruit les index de listes. Le JSON original reste dans `identity-backup/`. Un redémarrage reprend tout plan interrompu.

L’hôte migre les emplacements et champs qu’il gère. Si les données propres à une extension contiennent d’anciens identifiants, retrouvez les UUID via l’API de liste ou le contexte de l’événement courant puis actualisez les entrées. Si des noms de bases entrent en conflit ou si leur propriétaire est incertain, l’hôte conserve les originaux pour que l’auteur les rapproche.

## Limites d’isolation des mises à niveau incompatibles

La migration s’effectue par préréglage, projet d’extension et format de stockage. La version, la propriété et la lisibilité sont d’abord vérifiées, puis une copie temporaire est écrite. Le basculement n’a lieu qu’après relecture et vérification de cette copie ; la source précédente est conservée pour un retour arrière. Un préréglage ou un processus de travail endommagé ne doit pas empêcher l’ouverture des autres préréglages et des outils de réparation. Pendant la mise à niveau, la conversation ordinaire du préréglage concerné est suspendue, mais son éditeur, la configuration des modèles, le changement de préréglage et la reprise d’une réparation déjà engagée restent accessibles.

La vérification de compatibilité doit couvrir le point d’entrée, les modèles de rôle et les ressources d’extensions référencées. Le programme de mise à niveau ne doit dépendre que des capacités intégrées de l’hôte actuel, sans exiger le chargement préalable de l’extension à mettre à niveau. Tout nouveau format incompatible implique aussi la mise à jour des critères de détection, des chemins de migration et de retour arrière, des métadonnées d’export et des tests de réouverture. Les tests simulent dépendances manquantes, entrées malformées, coupures de courant, accès concurrents et exécutions répétées afin de vérifier l’absence de publication en double ou de modification accidentelle d’autres préréglages.

## Salles actives et archives portables

Les salles actives se trouvent dans `conversations/<preset>/<room>.library`. `RoomLibrary` met à jour `head`, `blocks`, `messages` et `ruler` dans une même transaction SQLite. Les pages de `blocks` et `messages` contiennent jusqu’à 80 enregistrements. La sauvegarde ignore les pages dont l’empreinte reste identique. À l’ouverture, le moteur lit d’abord l’en-tête et les résumés des pages. Il vérifie ensuite la révision avant de lire les enregistrements nécessaires. L’écriture ou l’export du document complet peut nécessiter la lecture de tout l’historique.

Lors de la première sélection d’une ancienne salle JSON, `Workspace.Select` crée une base temporaire, relit le document et le vérifie avant d’activer la base. La date de modification est conservée et l’original est déplacé dans `migration/room-v1.json` sous le répertoire de la salle. Pour l’ancien format Python, une copie est aussi enregistrée dans `migration/python-v1.json` avant conversion. Si une interruption laisse les deux fichiers sur place, la base a priorité. En cas de corruption, conservez les deux fichiers pour la récupération afin d’éviter d’écraser des modifications récentes.

L’export d’une salle ou d’une sauvegarde complète conserve le document principal de la salle dans `conversations/<preset>/<room>.json`. L’import reconstruit la base dans un répertoire temporaire. Les anciens documents Python sont convertis à la première sélection. Si les ID de salle coïncident, le contenu des documents détermine les conflits. La disposition des octets de SQLite peut varier à contenu identique.

## Stockage des branches et retour arrière

Les versions historiques des salles et des préréglages partagent un stockage adressé par contenu. Le manifeste de chaque fichier référence dans l’ordre des blocs de 32 Kio et enregistre la longueur d’origine et la somme de contrôle. Les blocs identiques sont réutilisés entre versions ; la restauration d’une branche ne dépend pas de l’existence de sa branche parente. Lors du premier traitement d’un fichier original ou d’un instantané gzip, la reconstruction est vérifiée octet par octet avant publication du manifeste, et le fichier original est conservé.

Le journal d’exécution partage les limites de version des instantanés. Une branche ordinaire hérite de l’historique des appels et de leurs accusés de réception ; les appels encore actifs lors de la bifurcation sont marqués comme interrompus. Lorsqu’un message est ajouté après une pause, l’instantané précédant son envoi conserve aussi les modifications préparées, le tour à reprendre et l’état de consommation des notifications. Il ne doit pas hériter de l’indicateur d’exécution active, des abonnements ni des sessions de fournisseurs externes de la branche parente. La bibliothèque temporaire de compactage conserve l’isolation du journal d’exécution.

Les exports contenant des branches utilisent le format v2 et n’incluent chaque bloc de contenu qu’une fois. À l’import, la portée des fichiers, les manifestes, les empreintes et la taille décompressée sont vérifiés. Les anciens clients ne peuvent pas lire v2 : conservez l’archive d’origine avant la mise à niveau. La version actuelle peut toujours importer v1. Pendant la réparation d’une mise à niveau, les anciens workers `PluginAgent` et leurs traces restent un historique en lecture seule, la bibliothèque de travail d’origine est conservée pour vérification et les anciens appels ne sont pas rejoués automatiquement. L’hôte enregistre une copie de chaque ancien brouillon reconnu en tant que projet du scénario actuel. PresetAgent utilise `PluginDev` pour ouvrir et réparer les brouillons concernés tout en conservant le signataire et la portée d’origine.
