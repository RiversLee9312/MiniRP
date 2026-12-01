<a id="topic-1"></a>

# Identifiants et migration de l’espace de travail

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · [English](../../en/project/workspace-identifiers.md) · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · [Español](../../es/project/workspace-identifiers.md) · **Français** · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

Le noyau attribue des UUID en minuscules aux Preset, Room et Chat. Dans une conversation ordinaire, la Room et le Chat partagent leur UUID. En mode choral, la Room et chaque Chat reçoivent un UUID distinct à leur création. Les extensions récupèrent les identifiants via l’[API Harness](../plugins/harness.md) ou Environment. Noms et étiquettes de rôle servent à l’affichage et à la recherche.

À la première ouverture d’un ancien espace, l’hôte le migre avant d’ouvrir catalogue, sessions et extensions. Il consigne le plan dans `identity-migration.json` puis le marque terminé. Il déplace les fichiers de session et de récupération SQLite, actualise les références connues des branches, sessions de préréglage, mondes, portées, cartes et abonnements, puis reconstruit les index de listes. Le JSON original reste dans `identity-backup/`. Un redémarrage reprend tout plan interrompu.

L’hôte migre les emplacements et champs qu’il gère. Si les données propres à une extension contiennent d’anciens identifiants, retrouvez les UUID via l’API de liste ou le contexte de l’événement courant puis actualisez les entrées. Si des noms de bases entrent en conflit ou si leur propriétaire est incertain, l’hôte conserve les originaux pour que l’auteur les rapproche.
