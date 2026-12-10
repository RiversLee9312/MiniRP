<a id="topic-1"></a>

# Connecter un abonnement de modèles

<!-- doc-languages -->
[简体中文](../../../project/provider-plans.md) · [繁體中文](../../zh-TW/project/provider-plans.md) · [English](../../en/project/provider-plans.md) · [日本語](../../ja/project/provider-plans.md) · [한국어](../../ko/project/provider-plans.md) · [Español](../../es/project/provider-plans.md) · **Français** · [Deutsch](../../de/project/provider-plans.md)
<!-- /doc-languages -->

MiniRP est un environnement natif de jeu de rôle agentique fondé sur le fonctionnement des agents de programmation. Ses sessions peuvent appeler des outils sur plusieurs tours, lire et écrire du code et des fichiers et déléguer à des sous-agents. Un abonnement donnant accès à une API de modèles standard peut être utilisé directement depuis MiniRP. Avant utilisation, vérifiez dans la documentation officielle les clients, usages, régions, modèles et conditions tarifaires autorisés.

Sur Android, choisissez un modèle de configuration dans « Paramètres → Fournisseurs → Ajouter un fournisseur », saisissez la clé API de l’abonnement puis activez et affectez les modèles dans « Modèles ». Sans liste disponible par API, ajoutez le modèle par son identifiant. Dans la WebUI de bureau, choisissez un modèle de configuration dans les paramètres des fournisseurs et renseignez la clé et l’identifiant du modèle. Le protocole et l’URL de base sont préremplis. Si la console de l’abonnement indique une adresse propre au compte, utilisez celle-ci.

<a id="topic-2"></a>

## Modèles de configuration et documentation officielle

- **OpenCode Go** propose des configurations Chat Completions, Responses et Messages. Utilisez la clé API de l’espace de travail abonné à Go. MiniRP charge la liste depuis l’API de modèles dédiée à Go et envoie un identifiant stable par session d’agent. [Connexion d’environnements tiers](https://opencode.ai/docs/console/harnesses/)
- **Command Code Provider API · GOAT** propose Chat Completions, Responses et Messages et filtre la liste selon les interfaces de chaque modèle. Pour Claude, choisissez Messages. Une clé API peut être créée avec GOAT ou toute offre incluant Provider API. [Provider API](https://commandcode.ai/docs/provider)
- **Kimi Code** propose Chat Completions en Chine et à l’international. Sans liste de modèles, `kimi-for-coding` est proposé comme point de départ ; on peut saisir un identifiant disponible dans l’abonnement, par exemple `k3.1-pro`. MiniRP renvoie le contenu du raisonnement dans les requêtes d’outils suivantes. [Accès API et modèles autorisés](https://www.kimi.com/code/docs/)
- **Volcengine Ark Agent Plan** fournit Chat Completions et Responses. Utilisez une clé propre à Agent Plan ; `ark-code-latest` suit le routage de la console. [Connexion d’outils compatibles](https://console.volcengine.com/ark/region%3Acn-beijing/docs/agent-plan-personal-other-tools)
- **BytePlus ModelArk Coding Plan** utilise l’adresse Chat Completions dédiée et `ark-code-latest`. Le quota est destiné aux outils de programmation officiellement pris en charge : vérifiez votre usage avant configuration. [Démarrage rapide](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-get-started) · [Usages autorisés](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-faq?redirect=1)
- **Alibaba Cloud Model Studio** propose Coding Plan et Token Plan. Utilisez la clé dédiée et les identifiants de modèles correspondant à l’abonnement. [URL de base et usages par offre](https://help.aliyun.com/zh/model-studio/base-url)
- **MiniMax M Plan** propose Chat Completions en Chine et à l’international. Indiquez la clé de l’abonnement de la plateforme concernée. Le raisonnement et la réponse peuvent être affichés séparément. [Chine](https://platform.minimax.cn/docs/m-plan/other-tools) · [International](https://platform.minimax.io/docs/m-plan/other-tools)
- **Xiaomi MiMo Token Plan** propose trois configurations de cluster : Chine, Singapour et Europe. Choisissez selon l’adresse de la console puis saisissez la clé correspondante. [Connexion rapide](https://mimo.mi.com/docs/zh-CN/tokenplan/Token%20Plan/quick-access)
- **Tencent Cloud TokenHub Token Plan** utilise la clé dédiée de l’offre et les identifiants indiqués pour le plan général ou Hy. [Démarrage de l’édition personnelle](https://cloud.tencent.com/document/product/1823/130119/)
- **Baidu Qianfan Token Plan** : obtenez la clé dédiée dans Qianfan et choisissez un modèle autorisé par le plan. Utilisez l’adresse Qianfan V2. [Exemple de connexion](https://cloud.baidu.com/doc/qianfan/s/Smovaaszj) · [Offre personnelle](https://cloud.baidu.com/product/qianfan_home/token_plan_personal.html)
- **Huawei Cloud MaaS Token Plan** utilise l’adresse `/plan/v2` du plan et l’identifiant du modèle choisi. [Paramètres officiels](https://support.huaweicloud.com/Token-Plan-maas/tokenplan-maas-0008.html)
- **iFlytek Astron Token Plan** utilise l’adresse dédiée au Token Plan. Le modèle de configuration peut renseigner l’identifiant `astron-code-latest`. [Guide de connexion de l’offre](https://www.xfyun.cn/doc/spark/TokenPlan.html)
- **StepFun Step Plan** propose des modèles de configuration pour la Chine et l’international, avec le point d’entrée régional `/step_plan/v1`. [Chine](https://platform.stepfun.com/step-plan) · [International](https://platform.stepfun.ai/step-plan) · [Exemple pour agents](https://docs.openclaw.ai/providers/stepfun)
- **Kilo Pass** s’utilise via Kilo Gateway API avec une clé API personnelle. Après souscription, vérifiez le quota disponible et la facturation dans Kilo. [Clé API](https://kilo.ai/docs/gateway/authentication) · [Offres et facturation](https://kilo.ai/inference)
- **Synthetic** utilise l’interface de modèles compatible OpenAI. Suivez les quotas et modalités de facturation de votre compte. [Chat Completions](https://dev.synthetic.new/docs/openai/chat-completions) · [Offres et quotas](https://synthetic.new/rate-limits)
- **Ollama Cloud** utilise le protocole natif Ollama et une clé API créée depuis le compte Ollama. [API de modèles cloud](https://docs.ollama.com/cloud)

Les utilisateurs ChatGPT Pro ou Business éligibles peuvent demander les crédits officiels associés à une organisation API, puis configurer le modèle **OpenAI** existant avec la clé API d’un projet de cette organisation. [Crédits API de l’abonnement](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)

Les utilisateurs Claude Max, Ultra ou Team éligibles peuvent demander des crédits API pour une organisation Claude Console, puis utiliser une clé de cette organisation dans le modèle **Anthropic** existant. [Crédits API de l’abonnement Claude](https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan)

Vérifiez séparément la compatibilité technique et l’éligibilité de chaque abonnement. Ainsi, les crédits GLM Coding Plan de Z.ai sont réservés aux outils pris en charge, tandis que le modèle **Z.ai** de MiniRP correspond à l’API de la plateforme. [FAQ du GLM Coding Plan](https://docs.z.ai/devpack/faq)
