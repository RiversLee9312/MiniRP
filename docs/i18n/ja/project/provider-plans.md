<a id="topic-1"></a>

# モデルのサブスクリプションを接続する

<!-- doc-languages -->
[简体中文](../../../project/provider-plans.md) · [繁體中文](../../zh-TW/project/provider-plans.md) · [English](../../en/project/provider-plans.md) · **日本語** · [한국어](../../ko/project/provider-plans.md) · [Español](../../es/project/provider-plans.md) · [Français](../../fr/project/provider-plans.md) · [Deutsch](../../de/project/provider-plans.md)
<!-- /doc-languages -->

MiniRP はコーディングエージェントの仕組みを用いたネイティブの Agentic RP Harness です。会話の中でツールを繰り返し呼び、コードやファイルを読み書きし、サブエージェントに作業を委任できます。標準モデル API を提供するサブスクリプションを直接接続できます。利用前に対象クライアント、用途、地域、モデル、課金条件を公式情報で確認してください。

Android は「設定 → プロバイダー → プロバイダーを追加」でテンプレートを選び、プランの API Key を入力し、「モデル」で有効化して割り当てます。一覧のない API では ID でモデルを追加できます。デスクトップ WebUI では、プロバイダー設定でテンプレートを選び、API キーとモデル ID を指定します。テンプレートがプロトコルと Base URL を設定します。アカウント専用アドレスが表示される場合はコンソールの値を使ってください。

<a id="topic-2"></a>

## テンプレートと公式ガイド

- **OpenCode Go** は Chat Completions、Responses、Messages のテンプレートを提供します。Go を契約したワークスペースの API Key を使います。MiniRP は専用の Go モデル API から一覧を読み、各エージェントセッションに安定した識別子を送ります。[サードパーティ Harness からの接続](https://opencode.ai/docs/console/harnesses/)
- **Command Code Provider API · GOAT** は Chat Completions、Responses、Messages に対応し、モデルが使える API に応じて一覧を絞り込みます。Claude は Messages を選択します。GOAT など Provider API を含むプランで API Key を発行できます。[Provider API](https://commandcode.ai/docs/provider)
- **Kimi Code** は中国国内向けと海外向けの Chat Completions テンプレートを提供します。一覧がない場合の出発点として `kimi-for-coding` を表示し、プランで実際に使える `k3.1-pro` などのモデル ID も指定できます。MiniRP は後続のツール呼び出し要求に推論内容を返します。[API 接続とモデル権限](https://www.kimi.com/code/docs/)
- **Volcengine Ark Agent Plan（火山方舟）** は Chat Completions と Responses に対応します。Agent Plan 専用 Key を使い、`ark-code-latest` はコンソールのモデルルーティングに従います。[互換ツールの接続](https://console.volcengine.com/ark/region%3Acn-beijing/docs/agent-plan-personal-other-tools)
- **BytePlus ModelArk Coding Plan** はプラン専用の Chat Completions アドレスと `ark-code-latest` を使います。クォータは公式対応の開発ツール向けです。設定前に用途を確認してください。[クイックスタート](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-get-started) · [利用範囲](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-faq?redirect=1)
- **Alibaba Cloud Model Studio（阿里云百炼）** は Coding Plan と Token Plan のテンプレートがあります。各プラン専用の Key とモデル ID を使います。[プラン別 Base URL と用途](https://help.aliyun.com/zh/model-studio/base-url)
- **MiniMax M Plan** は中国国内向けと海外向けの Chat Completions テンプレートを提供します。該当プラットフォームのサブスクリプション Key を使い、推論と回答を分けて表示できます。[中国](https://platform.minimax.cn/docs/m-plan/other-tools) · [海外](https://platform.minimax.io/docs/m-plan/other-tools)
- **Xiaomi MiMo Token Plan** は中国、シンガポール、欧州の 3 クラスターに対応します。プランのコンソールに表示されたアドレスでクラスターを選び、対応する Key を入力します。[接続手順](https://mimo.mi.com/docs/zh-CN/tokenplan/Token%20Plan/quick-access)
- **Tencent Cloud TokenHub Token Plan** は専用 Key と、通常または Hy プランで案内されるモデル ID を使います。[個人版クイックスタート](https://cloud.tencent.com/document/product/1823/130119/)
- **Baidu Qianfan Token Plan** は Qianfan で専用 Key を取得し、対応モデルを選びます。Qianfan V2 アドレスを使います。[接続例](https://cloud.baidu.com/doc/qianfan/s/Smovaaszj) · [個人向けプラン](https://cloud.baidu.com/product/qianfan_home/token_plan_personal.html)
- **Huawei Cloud MaaS Token Plan** は専用の `/plan/v2` アドレスと選択したモデル ID を使います。[公式接続パラメーター](https://support.huaweicloud.com/Token-Plan-maas/tokenplan-maas-0008.html)
- **iFlytek Astron Token Plan** は Token Plan 専用アドレスを使います。モデル ID `astron-code-latest` はテンプレートから入力できます。[接続ガイド](https://www.xfyun.cn/doc/spark/TokenPlan.html)
- **StepFun Step Plan** は中国国内向けと海外向けがあり、各地域の `/step_plan/v1` エンドポイントを使います。[中国](https://platform.stepfun.com/step-plan) · [海外](https://platform.stepfun.ai/step-plan) · [エージェント接続例](https://docs.openclaw.ai/providers/stepfun)
- **Kilo Pass** は Kilo Gateway API と個人の API Key を使います。契約後 Kilo で利用可能なクォータと課金方式を確認してください。[API Key](https://kilo.ai/docs/gateway/authentication) · [プランと料金](https://kilo.ai/inference)
- **Synthetic** は OpenAI 互換のモデルエンドポイントを使います。クォータと課金方法はアカウントの表示に従います。[Chat Completions](https://dev.synthetic.new/docs/openai/chat-completions) · [プランとクォータ](https://synthetic.new/rate-limits)
- **Ollama Cloud** は Ollama ネイティブプロトコルと、Ollama アカウントから発行した API Key を使います。[クラウドモデル API](https://docs.ollama.com/cloud)

対象の ChatGPT Pro または Business ユーザーは、公式窓口で API 組織に紐付いたクレジットを受け取り、その組織のプロジェクト API Key で既存の **OpenAI** テンプレートを設定できます。[サブスクリプションの API クレジット](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)

対象の Claude Max、Ultra、Team ユーザーは Claude Console 組織の API クレジットを受け取り、その組織の API Key で既存の **Anthropic** テンプレートを設定できます。[Claude サブスクリプションの API クレジット](https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan)

技術的な互換性と契約に基づく利用資格はサービスごとに確認してください。たとえば Z.ai の GLM Coding Plan のクォータは対応ツールだけで利用でき、MiniRP の **Z.ai** テンプレートはプラットフォーム API 向けです。[GLM Coding Plan FAQ](https://docs.z.ai/devpack/faq)
