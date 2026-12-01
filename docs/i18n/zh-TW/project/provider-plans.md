<a id="topic-1"></a>

# 連接模型訂閱服務

<!-- doc-languages -->
[简体中文](../../../project/provider-plans.md) · **繁體中文** · [English](../../en/project/provider-plans.md) · [日本語](../../ja/project/provider-plans.md) · [한국어](../../ko/project/provider-plans.md) · [Español](../../es/project/provider-plans.md) · [Français](../../fr/project/provider-plans.md) · [Deutsch](../../de/project/provider-plans.md)
<!-- /doc-languages -->

MiniRP 是原生的角色扮演智能體執行環境，設計上借鏡程式開發智能體。在同一段對話中，智能體可以多次呼叫工具、讀寫程式碼與檔案，也可以將工作交給子智能體。只要訂閱方案提供標準模型 API，就能在 MiniRP 中連線使用。設定前請先查閱官方說明，確認支援的用戶端、用途、地區、模型和計費方式。

在 Android 上，前往「設定 → 供應商 → 新增供應商」選擇範本，輸入方案的 API 金鑰，再到「模型」啟用模型並指派給智能體。若服務未提供模型清單，可直接輸入模型 ID。Windows 版則在 `/config` 選擇範本並填寫 API 金鑰及模型 ID。範本會自動帶入通訊協定和 Base URL。如果方案的管理控制台顯示帳戶專屬網址，請以該網址為準。

<a id="topic-2"></a>

## 範本與官方說明

- **OpenCode Go** 提供 Chat Completions、Responses 和 Messages 範本。使用已訂閱 Go 的工作區 API Key。MiniRP 從獨立的 Go 模型介面載入列表，為每個智能體會話傳送穩定的會話標識。[第三方 Harness 接入](https://opencode.ai/docs/console/harnesses/)
- **Command Code Provider API · GOAT** 提供 Chat Completions、Responses 和 Messages 範本，自動按模型支援的介面篩選列表。Claude 選 Messages。GOAT 或其他包含 Provider API 的檔位可建立 API Key。[Provider API](https://commandcode.ai/docs/provider)
- **Kimi Code** 提供中國與海外的 Chat Completions 範本。預設顯示 `kimi-for-coding` 作為無模型清單時的起點，也可以填寫訂閱方案實際開放的 `k3.1-pro` 等模型 ID。MiniRP 在後續工具呼叫請求中傳回推理內容。[API 接入與模型權限](https://www.kimi.com/code/docs/)
- **火山方舟 Agent Plan** 提供 Chat Completions 和 Responses 範本。使用 Agent Plan 專屬 Key，`ark-code-latest` 沿用管理控制台的模型路由。[相容工具串接方式](https://console.volcengine.com/ark/region%3Acn-beijing/docs/agent-plan-personal-other-tools)
- **BytePlus ModelArk Coding Plan** 使用訂閱方案專用 Chat Completions 地址和 `ark-code-latest`。該訂閱方案的額度面向官方支援的程式開發工具，配置前請核對自己的用途。[快速開始](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-get-started) · [使用範圍](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-faq?redirect=1)
- **阿里雲百鍊** 提供 Coding Plan 和 Token Plan 兩個範本。按訂閱方案使用對應的專屬 Key 和模型 ID。[各訂閱方案 Base URL 與用途](https://help.aliyun.com/zh/model-studio/base-url)
- **MiniMax M Plan** 提供中國與海外的 Chat Completions 範本。填寫對應平台的訂閱 Key，支援把推理與回答分開顯示。[中國](https://platform.minimax.cn/docs/m-plan/other-tools) · [海外](https://platform.minimax.io/docs/m-plan/other-tools)
- **小米 MiMo Token Plan** 提供中國、新加坡、歐洲三個叢集範本。根據訂閱方案管理控制台的地址選叢集，再填對應 Key。[快速設定](https://mimo.mi.com/docs/zh-CN/tokenplan/Token%20Plan/quick-access)
- **騰訊雲 TokenHub Token Plan** 使用訂閱方案專屬 Key，以及通用或 Hy 訂閱方案列出的模型 ID。[個人版快速入門](https://cloud.tencent.com/document/product/1823/130119/)
- **百度千帆 Token Plan** 在千帆獲取訂閱專屬 Key，再選擇訂閱方案支援的模型。該訂閱方案使用千帆 V2 地址。[串接範例](https://cloud.baidu.com/doc/qianfan/s/Smovaaszj) · [個人訂閱方案](https://cloud.baidu.com/product/qianfan_home/token_plan_personal.html)
- **華為雲 MaaS Token Plan** 使用訂閱方案專用的 `/plan/v2` 地址和所選模型 ID。[官方連線參數](https://support.huaweicloud.com/Token-Plan-maas/tokenplan-maas-0008.html)
- **訊飛星辰 Astron Token Plan** 使用 Token Plan 專用地址。模型 ID `astron-code-latest` 可透過範本填入。[訂閱方案串接說明](https://www.xfyun.cn/doc/spark/TokenPlan.html)
- **階躍星辰 Step Plan** 提供中國和海外範本，使用各地區的 `/step_plan/v1` 入口。[中國](https://platform.stepfun.com/step-plan) · [海外](https://platform.stepfun.ai/step-plan) · [智能體串接範例](https://docs.openclaw.ai/providers/stepfun)
- **Kilo Pass** 透過 Kilo Gateway API 和個人 API Key 使用。開啟訂閱後在 Kilo 核對可用額度及計費方式。[API Key](https://kilo.ai/docs/gateway/authentication) · [訂閱方案與計費](https://kilo.ai/inference)
- **Synthetic** 使用 OpenAI 相容模型入口，按帳戶顯示的額度和計費方式使用。[Chat Completions](https://dev.synthetic.new/docs/openai/chat-completions) · [訂閱方案與額度](https://synthetic.new/rate-limits)
- **Ollama Cloud** 使用 Ollama 原生協議和從 Ollama 帳號建立的 API Key。[雲模型 API](https://docs.ollama.com/cloud)

符合條件的 ChatGPT Pro 或 Business 使用者可在官方領取關聯到 API 組織的額度，再用該組織的專案 API Key 配置現有的 **OpenAI** 範本。[訂閱 API 額度](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)

符合條件的 Claude Max、Ultra 或 Team 使用者可領取到 Claude Console 組織的 API 額度，再用該組織的 API Key 配置現有的 **Anthropic** 範本。[Claude 訂閱 API 額度](https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan)

各服務的技術相容性和訂閱資格分別核對。例如，Z.ai 的 GLM Coding Plan 額度僅適用於其支援的工具，MiniRP 的 **Z.ai** 範本對應平台 API。[GLM Coding Plan 常見問題](https://docs.z.ai/devpack/faq)
