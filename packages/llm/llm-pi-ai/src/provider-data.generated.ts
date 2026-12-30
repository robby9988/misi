/** Generated from the installed pi-ai catalog. Run pnpm gen-provider-data; do not edit. */

import type { BuiltinProvider } from '@earendil-works/pi-ai/providers/all'
import type { LlmConfigurableProvider } from '@deepseek-ai/dsh-llm'

type ProviderData = Pick<LlmConfigurableProvider, 'defaultBaseURL' | 'baseURLEnv'> & {
  name: string
  servesChat: boolean
  env: readonly string[]
  oauthLabel?: string
  apiKeyLabel?: string
}

/** Catalog endpoints, display metadata, and environment names; no credentials are evaluated at runtime. */
export const PROVIDER_DATA: Record<BuiltinProvider, ProviderData> & Partial<Record<string, ProviderData>> = {
  'amazon-bedrock': { name: 'Amazon Bedrock', servesChat: true, env: ['AWS_BEARER_TOKEN_BEDROCK', 'AWS_PROFILE', 'AWS_ACCESS_KEY_ID', 'AWS_SECRET_ACCESS_KEY', 'AWS_CONTAINER_CREDENTIALS_RELATIVE_URI', 'AWS_CONTAINER_CREDENTIALS_FULL_URI', 'AWS_WEB_IDENTITY_TOKEN_FILE'], apiKeyLabel: 'AWS credentials or bearer token', baseURLEnv: ['AWS_REGION', 'AWS_DEFAULT_REGION'] },
  'ant-ling': { name: 'Ant Ling', servesChat: true, env: ['ANT_LING_API_KEY'], apiKeyLabel: 'Ant Ling API key', defaultBaseURL: 'https://api.ant-ling.com/v1' },
  'anthropic': { name: 'Anthropic', servesChat: true, env: ['ANTHROPIC_AUTH_TOKEN', 'ANTHROPIC_OAUTH_TOKEN', 'ANTHROPIC_API_KEY', 'ANTHROPIC_FEDERATION_RULE_ID', 'ANTHROPIC_ORGANIZATION_ID', 'ANTHROPIC_IDENTITY_TOKEN_FILE', 'ANTHROPIC_SERVICE_ACCOUNT_ID', 'ANTHROPIC_WORKSPACE_ID'], oauthLabel: 'Anthropic (Claude Pro/Max)', apiKeyLabel: 'Anthropic API key', defaultBaseURL: 'https://api.anthropic.com' },
  'azure': { name: 'Azure', servesChat: true, env: ['AZURE_OPENAI_API_KEY'], apiKeyLabel: 'Azure OpenAI API key', baseURLEnv: ['AZURE_OPENAI_BASE_URL', 'AZURE_OPENAI_RESOURCE_NAME'] },
  'baseten': { name: 'Baseten', servesChat: true, env: ['BASETEN_API_KEY'], apiKeyLabel: 'Baseten API key', defaultBaseURL: 'https://inference.baseten.co/v1' },
  'cerebras': { name: 'Cerebras', servesChat: true, env: ['CEREBRAS_API_KEY'], apiKeyLabel: 'Cerebras API key', defaultBaseURL: 'https://api.cerebras.ai/v1' },
  'cloudflare-ai-gateway': { name: 'Cloudflare AI Gateway', servesChat: true, env: ['CLOUDFLARE_API_KEY', 'CLOUDFLARE_ACCOUNT_ID', 'CLOUDFLARE_GATEWAY_ID'], apiKeyLabel: 'Cloudflare API key', baseURLEnv: ['CLOUDFLARE_ACCOUNT_ID', 'CLOUDFLARE_GATEWAY_ID'] },
  'cloudflare-workers-ai': { name: 'Cloudflare Workers AI', servesChat: true, env: ['CLOUDFLARE_API_KEY', 'CLOUDFLARE_ACCOUNT_ID'], apiKeyLabel: 'Cloudflare API key', baseURLEnv: ['CLOUDFLARE_ACCOUNT_ID'] },
  'deepseek': { name: 'DeepSeek', servesChat: true, env: ['DEEPSEEK_API_KEY'], apiKeyLabel: 'DeepSeek API key', defaultBaseURL: 'https://api.deepseek.com' },
  'fireworks': { name: 'Fireworks', servesChat: true, env: ['FIREWORKS_API_KEY'], apiKeyLabel: 'Fireworks API key', defaultBaseURL: 'https://api.fireworks.ai/inference' },
  'github-copilot': { name: 'GitHub Copilot', servesChat: true, env: ['COPILOT_GITHUB_TOKEN'], oauthLabel: 'GitHub Copilot', apiKeyLabel: 'GitHub Copilot token', defaultBaseURL: 'https://api.individual.githubcopilot.com' },
  'google': { name: 'Google', servesChat: true, env: ['GEMINI_API_KEY'], apiKeyLabel: 'Gemini API key', defaultBaseURL: 'https://generativelanguage.googleapis.com/v1beta' },
  'google-vertex': { name: 'Google Vertex AI', servesChat: true, env: ['GOOGLE_CLOUD_API_KEY', 'GOOGLE_APPLICATION_CREDENTIALS', 'GOOGLE_CLOUD_PROJECT', 'GCLOUD_PROJECT', 'GOOGLE_CLOUD_LOCATION'], apiKeyLabel: 'Google Cloud credentials', baseURLEnv: ['GOOGLE_CLOUD_PROJECT', 'GCLOUD_PROJECT', 'GOOGLE_CLOUD_LOCATION'] },
  'groq': { name: 'Groq', servesChat: true, env: ['GROQ_API_KEY'], apiKeyLabel: 'Groq API key', defaultBaseURL: 'https://api.groq.com/openai/v1' },
  'huggingface': { name: 'Hugging Face', servesChat: true, env: ['HF_TOKEN'], apiKeyLabel: 'Hugging Face token', defaultBaseURL: 'https://router.huggingface.co/v1' },
  'kimi-coding': { name: 'Kimi For Coding', servesChat: true, env: ['KIMI_API_KEY'], oauthLabel: 'Sign in with Kimi Code', apiKeyLabel: 'Kimi API key', defaultBaseURL: 'https://api.kimi.com/coding/v1' },
  'meta': { name: 'Meta', servesChat: true, env: ['META_API_KEY'], oauthLabel: 'Sign in with Meta', apiKeyLabel: 'Meta Model API key', defaultBaseURL: 'https://api.meta.ai/v1' },
  'minimax': { name: 'MiniMax', servesChat: true, env: ['MINIMAX_API_KEY'], apiKeyLabel: 'MiniMax API key', defaultBaseURL: 'https://api.minimax.io/anthropic' },
  'minimax-cn': { name: 'MiniMax CN', servesChat: true, env: ['MINIMAX_CN_API_KEY'], apiKeyLabel: 'MiniMax CN API key', defaultBaseURL: 'https://api.minimaxi.com/anthropic' },
  'mistral': { name: 'Mistral', servesChat: true, env: ['MISTRAL_API_KEY'], apiKeyLabel: 'Mistral API key', defaultBaseURL: 'https://api.mistral.ai' },
  'moonshotai': { name: 'Moonshot AI', servesChat: true, env: ['MOONSHOT_API_KEY'], apiKeyLabel: 'Moonshot AI API key', defaultBaseURL: 'https://api.moonshot.ai/v1' },
  'moonshotai-cn': { name: 'Moonshot AI CN', servesChat: true, env: ['MOONSHOT_API_KEY'], apiKeyLabel: 'Moonshot AI API key', defaultBaseURL: 'https://api.moonshot.cn/v1' },
  'nvidia': { name: 'NVIDIA', servesChat: true, env: ['NVIDIA_API_KEY'], apiKeyLabel: 'NVIDIA API key', defaultBaseURL: 'https://integrate.api.nvidia.com/v1' },
  'openai': { name: 'OpenAI', servesChat: true, env: ['OPENAI_API_KEY'], oauthLabel: 'Sign in with ChatGPT', apiKeyLabel: 'OpenAI API key', defaultBaseURL: 'https://api.openai.com/v1' },
  'openai-codex': { name: 'OpenAI Codex (legacy)', servesChat: true, env: [], oauthLabel: 'OpenAI (ChatGPT Plus/Pro)', defaultBaseURL: 'https://chatgpt.com/backend-api' },
  'opencode': { name: 'OpenCode Zen', servesChat: true, env: ['OPENCODE_API_KEY'], apiKeyLabel: 'OpenCode API key' },
  'opencode-go': { name: 'OpenCode Go', servesChat: true, env: ['OPENCODE_API_KEY'], apiKeyLabel: 'OpenCode API key' },
  'openrouter': { name: 'OpenRouter', servesChat: true, env: ['OPENROUTER_API_KEY'], oauthLabel: 'Sign in with OpenRouter', apiKeyLabel: 'OpenRouter API key', defaultBaseURL: 'https://openrouter.ai/api/v1' },
  'qwen-token-plan': { name: 'Qwen Token Plan', servesChat: true, env: ['QWEN_TOKEN_PLAN_API_KEY'], apiKeyLabel: 'Qwen Token Plan API key', defaultBaseURL: 'https://token-plan.ap-southeast-1.maas.aliyuncs.com/compatible-mode/v1' },
  'qwen-token-plan-cn': { name: 'Qwen Token Plan CN', servesChat: true, env: ['QWEN_TOKEN_PLAN_CN_API_KEY'], apiKeyLabel: 'Qwen Token Plan CN API key', defaultBaseURL: 'https://token-plan.cn-beijing.maas.aliyuncs.com/compatible-mode/v1' },
  'qwen-token-plan-individual': { name: 'Qwen Token Plan Individual', servesChat: true, env: ['QWEN_TOKEN_PLAN_API_KEY'], apiKeyLabel: 'Qwen Token Plan Individual API key', defaultBaseURL: 'https://token-plan.ap-southeast-1.maas.aliyuncs.com/compatible-mode/v1' },
  'radius': { name: 'Radius', servesChat: true, env: ['RADIUS_API_KEY'], oauthLabel: 'Radius', apiKeyLabel: 'Radius API key', defaultBaseURL: 'https://radius.pi.dev/v1' },
  'together': { name: 'Together', servesChat: true, env: ['TOGETHER_API_KEY'], apiKeyLabel: 'Together API key', defaultBaseURL: 'https://api.together.ai/v1' },
  'typesafe': { name: 'TypeSafe', servesChat: false, env: ['TYPESAFE_API_KEY'], apiKeyLabel: 'TypeSafe API key' },
  'vercel-ai-gateway': { name: 'Vercel AI Gateway', servesChat: true, env: ['AI_GATEWAY_API_KEY'], apiKeyLabel: 'Vercel AI Gateway API key', defaultBaseURL: 'https://ai-gateway.vercel.sh' },
  'xai': { name: 'xAI', servesChat: true, env: ['XAI_API_KEY'], oauthLabel: 'Sign in with SuperGrok or X Premium', apiKeyLabel: 'xAI API key', defaultBaseURL: 'https://api.x.ai/v1' },
  'xiaomi': { name: 'Xiaomi', servesChat: true, env: ['XIAOMI_API_KEY'], apiKeyLabel: 'Xiaomi API key', defaultBaseURL: 'https://api.xiaomimimo.com/v1' },
  'xiaomi-token-plan-ams': { name: 'Xiaomi Token Plan AMS', servesChat: true, env: ['XIAOMI_TOKEN_PLAN_AMS_API_KEY'], apiKeyLabel: 'Xiaomi Token Plan AMS API key', defaultBaseURL: 'https://token-plan-ams.xiaomimimo.com/v1' },
  'xiaomi-token-plan-cn': { name: 'Xiaomi Token Plan CN', servesChat: true, env: ['XIAOMI_TOKEN_PLAN_CN_API_KEY'], apiKeyLabel: 'Xiaomi Token Plan CN API key', defaultBaseURL: 'https://token-plan-cn.xiaomimimo.com/v1' },
  'xiaomi-token-plan-sgp': { name: 'Xiaomi Token Plan SGP', servesChat: true, env: ['XIAOMI_TOKEN_PLAN_SGP_API_KEY'], apiKeyLabel: 'Xiaomi Token Plan SGP API key', defaultBaseURL: 'https://token-plan-sgp.xiaomimimo.com/v1' },
  'zai': { name: 'Z.AI', servesChat: true, env: ['ZAI_API_KEY'], apiKeyLabel: 'Z.AI API key', defaultBaseURL: 'https://api.z.ai/api/coding/paas/v4' },
  'zai-coding-cn': { name: 'Z.AI Coding CN', servesChat: true, env: ['ZAI_CODING_CN_API_KEY'], apiKeyLabel: 'Z.AI Coding CN API key', defaultBaseURL: 'https://open.bigmodel.cn/api/coding/paas/v4' },
}
