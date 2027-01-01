<script setup lang="ts">
import { reactive, computed, onMounted, shallowRef } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { NAlert, NForm, NFormItem, NInput, NCheckbox, NModal, NDropdown, useMessage } from 'naive-ui'
import AppIcon from '@/components/AppIcon.vue'
import { useI18n } from 'vue-i18n'
import { authApi, externalAuthApi, ApiError } from '@/api'
import type { LoginOutput } from '@/types/api'
import { useUserStore } from '@/stores/user'
import { useAuthStore } from '@/stores/auth'
import { useAppStore } from '@/stores/app'
import { useSite } from '@/composables/useSite'
import { resetRouter } from '@/router'
import { translateError } from '@/utils/error'
import TenonLogo from '@/components/TenonLogo.vue'
import BrandIcon from '@/components/oauth/BrandIcon.vue'
import { useLoginCaptcha } from './useLoginCaptcha'
import { useLoginSms } from './useLoginSms'
import { useLoginTotp } from './useLoginTotp'
import { useLoginSso } from './useLoginSso'

// 皮肤外壳自带品牌栏时(如双栏),不再在卡内重复 logo/标题/页脚(showFooter=false 由外壳自绘版权)。
withDefaults(defineProps<{
  showLogo?: boolean
  showTitle?: boolean
  showFooter?: boolean
  presentation?: 'default' | 'brand'
}>(), {
  showLogo: true,
  showTitle: true,
  showFooter: true,
  presentation: 'default',
})

const router = useRouter()
const route = useRoute()
const message = useMessage()
const { t } = useI18n()
const user = useUserStore()
const auth = useAuthStore()
const app = useAppStore()
const { site, appVersion, loadSite } = useSite()
const year = new Date().getFullYear()

/** 未绑定 SSO 后带回:登录成功后须确认再 claim(防静默抢绑) */
const pendingLink = computed(() =>
  typeof route.query.pendingLink === 'string' ? route.query.pendingLink : '',
)
const pendingProvider = computed(() =>
  typeof route.query.provider === 'string' ? route.query.provider : '',
)
const pendingDisplayName = computed(() =>
  typeof route.query.displayName === 'string' ? route.query.displayName : '',
)
const pendingConfirmShow = shallowRef(false)
const pendingClaimBusy = shallowRef(false)
const pendingClaimToken = shallowRef('')

// ponytail: 开发环境预填超管账号密码,免得每次手敲;生产(build)下 import.meta.env.DEV 为 false,留空。
// SSO pending-link 场景故意不预填密码:解绑后 GitHub 会落到本页,预填+一点就 claim 看起来像「SSO 直接进了」。
const devPassword = import.meta.env.DEV ? 'Tenon@123456' : ''
const model = reactive(
  import.meta.env.DEV && !pendingLink.value
    ? { account: 'superAdmin', password: devPassword, remember: true }
    : {
        account: import.meta.env.DEV ? 'superAdmin' : '',
        password: '',
        remember: true,
      },
)
const accountLoading = shallowRef(false)

// 登录形态:账号密码 / 短信免密 / 短信二次验证(40009) / TOTP 二次验证(40018)
// 强制 MFA 未绑定(40020)用 Modal 引导,不切 mode,登录页默认也不常驻绑定链接
const mode = shallowRef<'account' | 'sms' | 'mfa' | 'totp'>('account')

const captcha = useLoginCaptcha()
const sms = useLoginSms()
const totpFlow = useLoginTotp()
const sso = useLoginSso()
const { smsModel, challenge: mfa, countdown } = sms
const { challenge: totp } = totpFlow
const {
  enabled: captchaEnabled,
  captchaSvg,
  captchaCode,
  captchaType,
  error: captchaError,
  loading: captchaLoading,
  ready: captchaReady,
} = captcha
const {
  providers: ssoProviders,
  split: ssoSplit,
  overflowOptions: ssoOverflowOptions,
} = sso
const loading = computed(() => accountLoading.value || sms.loading.value || totpFlow.loading.value || captchaLoading.value)
// 强制 MFA 但未绑定(40020):弹窗 + 带到 /mfa/bind 的账号
const bindRequiredShow = shallowRef(false)
const bindAccount = shallowRef('')

// math 类型需算出结果再输入,提示语不同;其余类型统一“请输入验证码”。
const captchaHint = computed(() =>
  captchaType.value === 'math' ? t('login.captchaMathPlaceholder') : t('login.captchaPlaceholder'),
)

onMounted(async () => {
  // 站点信息全站共用(useSite 去重);验证码开关据此运行时驱动,启用才拉图。
  await loadSite()
  await captcha.configure(site.captchaEnabled)
  void sso.load()

  // SSO 回调带回的 TOTP 挑战:直接进入 totp 完成态
  const q = router.currentRoute.value.query
  const ch = typeof q.totpChallenge === 'string' ? q.totpChallenge : ''
  if (ch) {
    totpFlow.start(ch)
    mode.value = 'totp'
  }
})

// 主按钮取 accent 实心。层级由 48px 高 + 600 字重 + 独占整行给足,不靠渐变和光晕;
// 与 web-react 的平面主色按钮对齐(渐变只留给头像,见 DESIGN.md §7.1)。
const heroStyle = computed(() => ({ background: app.accent }))

const pendingProviderLabel = computed(() => {
  const code = pendingProvider.value
  if (!code) return t('oauth.thirdParty')
  const hit = ssoProviders.value.find((p) => p.code === code)
  return hit?.displayName || code
})
async function enterHome() {
  await router.replace('/')
}

async function finishLogin(res: LoginOutput) {
  // 每次登录都清动态路由/授权态,否则上次会话的 routesReady=true 会跳过 enterInitial,
  // 菜单壳在、业务路由未重建 → 进系统后处处 404(绑定 MFA 后回登录再登最易踩中)。
  resetRouter()
  auth.reset()
  user.setSession(res)

  // 现场绑定:不静默 claim——须用户确认,并依赖服务端 binder cookie 同浏览器校验
  const link = pendingLink.value
  if (link) {
    pendingClaimToken.value = link
    pendingConfirmShow.value = true
    return
  }
  message.success(t('login.success'))
  await enterHome()
}

const pendingConfirmIdentity = computed(() =>
  pendingDisplayName.value
    ? t('oauth.pendingLinkIdentity', { display: pendingDisplayName.value })
    : '',
)

async function confirmPendingBind() {
  if (pendingClaimBusy.value) return
  pendingClaimBusy.value = true
  try {
    await externalAuthApi.claimPendingLink(pendingClaimToken.value)
    message.success(t('oauth.pendingLinkSuccess', { name: pendingProviderLabel.value }))
  } catch (e) {
    message.warning(translateError(e))
  } finally {
    pendingClaimBusy.value = false
    pendingConfirmShow.value = false
    pendingClaimToken.value = ''
  }
  await enterHome()
}

async function skipPendingBind() {
  pendingConfirmShow.value = false
  pendingClaimToken.value = ''
  message.success(t('login.success'))
  await enterHome()
}

async function onSubmit() {
  // 键盘连续提交与按钮共享忙碌状态，避免重复消耗一次性验证码。
  if (loading.value) return
  if (mode.value === 'mfa') return onMfaSubmit()
  if (mode.value === 'totp') return onTotpSubmit()
  if (mode.value === 'sms') return onSmsSubmit()

  if (!model.account || !model.password) {
    message.warning(t('login.required'))
    return
  }
  if (!captchaReady.value) {
    message.error(captchaError.value || t('error._fallback'))
    return
  }
  if (captchaEnabled.value && !captchaCode.value) {
    message.warning(t('login.captchaRequired'))
    return
  }
  accountLoading.value = true
  try {
    const res = await authApi.login({
      account: model.account,
      password: model.password,
      ...captcha.requestFields(),
    })
    await finishLogin(res)
  } catch (e) {
    // 40018 = 密码已过、需 TOTP 二次验证
    if (e instanceof ApiError && e.code === 40018 && e.args) {
      totpFlow.start(String(e.args.challengeId ?? ''))
      mode.value = 'totp'
    } else if (e instanceof ApiError && e.code === 40020) {
      // 40020 = 强制 MFA 未绑定 → Modal 引导自助设置(登录页默认不常驻链接)
      bindAccount.value = model.account.trim()
      bindRequiredShow.value = true
    } else if (e instanceof ApiError && e.code === 40009 && e.args) {
      // 40009 = 密码已过、需短信二次验证
      sms.startChallenge({
        challengeId: String(e.args.challengeId ?? ''),
        phoneMask: String(e.args.phoneMask ?? ''),
        resendSeconds: Number(e.args.resendSeconds ?? 60),
      })
      mode.value = 'mfa'
    } else {
      message.error(translateError(e))
    }
    await captcha.refreshAfterUse()
  } finally {
    accountLoading.value = false
  }
}

function closeBindRequired() {
  bindRequiredShow.value = false
}

function goBindAuthenticator() {
  const account = bindAccount.value || model.account.trim()
  bindRequiredShow.value = false
  void router.push({ path: '/mfa/bind', query: account ? { account } : {} })
}

function goRecovery() {
  const account = model.account.trim() || bindAccount.value
  void router.push({ path: '/mfa/bind', query: { ...(account ? { account } : {}), mode: 'recovery' } })
}

async function onMfaSubmit() {
  if (!mfa.code) {
    message.warning(t('login.smsCodePlaceholder'))
    return
  }
  try {
    await finishLogin(await sms.submitChallenge())
  } catch (e) {
    message.error(translateError(e))
  }
}

async function onTotpSubmit() {
  if (!totp.code) {
    message.warning(t('login.totpPlaceholder'))
    return
  }
  try {
    await finishLogin(await totpFlow.submit())
  } catch (e) {
    message.error(translateError(e))
  }
}

async function onMfaResend() {
  if (countdown.value > 0) return
  try {
    await sms.resendChallenge()
    message.success(t('login.smsSent'))
  } catch (e) {
    message.error(translateError(e))
  }
}

function backToAccount() {
  mode.value = 'account'
  sms.resetChallenge()
  totpFlow.reset()
}

async function onSendSmsCode() {
  if (countdown.value > 0) return
  if (!smsModel.phone) {
    message.warning(t('login.phonePlaceholder'))
    return
  }
  if (!captchaReady.value) {
    message.error(captchaError.value || t('error._fallback'))
    return
  }
  if (captchaEnabled.value && !captchaCode.value) {
    message.warning(t('login.captchaRequired'))
    return
  }
  try {
    await sms.sendLoginCode(captcha.requestFields())
    message.success(t('login.smsSent'))
  } catch (e) {
    message.error(translateError(e))
  }
  await captcha.refreshAfterUse()
}

async function onSmsSubmit() {
  if (!smsModel.phone || !smsModel.code) {
    message.warning(t('login.smsRequired'))
    return
  }
  try {
    await finishLogin(await sms.submitLogin())
  } catch (e) {
    message.error(translateError(e))
  }
}
</script>

<template>
  <div class="login-form" :class="{ 'login-form-brand': presentation === 'brand' }">
    <div v-if="showLogo" class="lf-brand">
      <!-- 站点 logo:后台配了图片地址用 <img>,否则回退内置矢量 logo(留空即回退) -->
      <img v-if="site.logo" :src="site.logo" :alt="site.title" class="lf-logo" />
      <TenonLogo v-else :size="34" />
      <span class="lf-word">{{ site.title }}</span>
    </div>

    <n-alert
      v-if="pendingLink"
      type="info"
      :bordered="false"
      class="lf-pending-alert"
      :title="t('oauth.pendingLinkTitle', { name: pendingProviderLabel })"
    >
      {{ t('oauth.pendingLinkHint', { name: pendingProviderLabel }) }}
    </n-alert>

    <!-- 短信二次验证:密码已过,凭挑战 + 短信码完成登录 -->
    <template v-if="mode === 'mfa'">
      <h2 v-if="showTitle" class="lf-title">{{ t('login.mfaTitle', { phone: mfa.phoneMask }) }}</h2>
      <p class="lf-hint-line">{{ t('login.mfaSub') }}</p>
      <n-form @keyup.enter="onSubmit">
        <n-form-item :label="t('login.smsCode')" path="code">
          <n-input v-model:value="mfa.code" :placeholder="t('login.smsCodePlaceholder')" size="large" :maxlength="6">
            <template #prefix><AppIcon icon="ph:chat-circle-text" /></template>
          </n-input>
        </n-form-item>
        <div class="row lf-between">
          <button type="button" class="lf-link" @keyup.enter.stop @click="backToAccount">{{ t('login.backToPassword') }}</button>
          <button type="button" class="lf-link" @keyup.enter.stop :class="{ 'lf-link-disabled': countdown > 0 }" :disabled="countdown > 0" @click="onMfaResend">
            {{ countdown > 0 ? t('login.resendAfter', { s: countdown }) : t('login.sendCode') }}
          </button>
        </div>
        <button class="hero-btn" type="button" :style="heroStyle" :disabled="loading" @click.prevent="onSubmit">
          {{ loading ? t('common.loading') : t('login.submit') }}
        </button>
      </n-form>
    </template>

    <!-- TOTP 二次验证:密码已过,凭 Authenticator 动态口令完成登录 -->
    <template v-else-if="mode === 'totp'">
      <h2 v-if="showTitle" class="lf-title">{{ t('login.totpTitle') }}</h2>
      <p class="lf-hint-line">{{ t('login.totpSub') }}</p>
      <n-form @keyup.enter="onSubmit">
        <n-form-item :label="t('login.totpCode')" path="code">
          <n-input v-model:value="totp.code" :placeholder="t('login.totpPlaceholder')" size="large" :maxlength="6">
            <template #prefix><AppIcon icon="ph:shield-check" /></template>
          </n-input>
        </n-form-item>
        <div class="row lf-between">
          <button type="button" class="lf-link" @keyup.enter.stop @click="backToAccount">{{ t('login.backToPassword') }}</button>
          <button type="button" class="lf-link" @keyup.enter.stop @click="goRecovery">{{ t('login.useRecovery') }}</button>
        </div>
        <button class="hero-btn" type="button" :style="heroStyle" :disabled="loading" @click.prevent="onSubmit">
          {{ loading ? t('common.loading') : t('login.submit') }}
        </button>
      </n-form>
    </template>

    <template v-else>
      <h2 v-if="showTitle" class="lf-title">{{ t(presentation === 'brand' ? 'login.welcome' : 'login.title') }}</h2>
      <p v-if="presentation === 'brand'" class="lf-welcome-sub">{{ t('login.welcomeSub') }}</p>
      <n-form :model="mode === 'account' ? model : smsModel" @keyup.enter="onSubmit">
        <template v-if="mode === 'account'">
          <n-form-item :label="t('login.account')" path="account">
            <n-input v-model:value="model.account" :placeholder="t('login.accountPlaceholder')" size="large">
              <template #prefix><AppIcon icon="ph:user" /></template>
            </n-input>
          </n-form-item>
          <n-form-item :label="t('login.password')" path="password">
            <n-input
              v-model:value="model.password"
              type="password"
              show-password-on="click"
              :placeholder="t('login.passwordPlaceholder')"
              size="large"
            >
              <template #prefix><AppIcon icon="ph:lock" /></template>
            </n-input>
          </n-form-item>
        </template>
        <template v-else>
          <n-form-item :label="t('login.phone')" path="phone">
            <n-input v-model:value="smsModel.phone" :placeholder="t('login.phonePlaceholder')" size="large" :maxlength="20">
              <template #prefix><AppIcon icon="ph:device-mobile" /></template>
            </n-input>
          </n-form-item>
        </template>
        <n-form-item v-if="captchaEnabled" :label="t('login.captcha')" path="captcha">
          <n-alert v-if="captchaError" class="lf-captcha-error" type="error" :show-icon="true">
            <span>{{ captchaError }}</span>
            <button type="button" class="lf-captcha-retry" :disabled="captchaLoading" @click="captcha.load">
              {{ t('common.retry') }}
            </button>
          </n-alert>
          <div v-else class="lf-captcha">
            <n-input
              v-model:value="captchaCode"
              :placeholder="captchaHint"
              size="large"
              :disabled="!captchaReady || captchaLoading"
              @keyup.enter="onSubmit"
            >
              <template #prefix><AppIcon icon="ph:shield-check" /></template>
            </n-input>
            <!-- SVG 来自本站后端;点击重取一张(一次性票据) -->
            <button type="button" class="lf-captcha-img" :title="t('login.captchaPlaceholder')" :disabled="captchaLoading" @click="captcha.load" v-html="captchaSvg" />
          </div>
        </n-form-item>
        <n-form-item v-if="mode === 'sms'" :label="t('login.smsCode')" path="code">
          <div class="lf-captcha">
            <n-input v-model:value="smsModel.code" :placeholder="t('login.smsCodePlaceholder')" size="large" :maxlength="6">
              <template #prefix><AppIcon icon="ph:chat-circle-text" /></template>
            </n-input>
            <button type="button" class="lf-send-btn" :disabled="countdown > 0" @click="onSendSmsCode">
              {{ countdown > 0 ? t('login.resendAfter', { s: countdown }) : t('login.sendCode') }}
            </button>
          </div>
        </n-form-item>
        <div class="row lf-between">
          <n-checkbox v-if="mode === 'account'" v-model:checked="model.remember">{{ t('login.remember') }}</n-checkbox>
          <span v-else />
          <button v-if="site.smsLoginEnabled" type="button" class="lf-link" @keyup.enter.stop @click="mode = mode === 'account' ? 'sms' : 'account'">
            {{ mode === 'account' ? t('login.smsLogin') : t('login.accountLogin') }}
          </button>
        </div>
        <button class="hero-btn" type="button" :style="heroStyle" :disabled="loading" @click.prevent="onSubmit">
          {{ loading ? t('common.loading') : t('login.submit') }}
        </button>
      </n-form>
      <p v-if="devPassword && !pendingLink && mode === 'account'" class="lf-dev-login">
        {{ t('login.devDefaults') }} <code>superAdmin</code> / <code>{{ devPassword }}</code>
      </p>

      <!-- 第三方登录：仅展示后端启用的提供方。 -->
      <template v-if="ssoProviders.length">
        <div class="lf-divider"><span>{{ t('login.otherMethods') }}</span></div>
        <div class="lf-sso">
          <a
            v-for="p in ssoSplit.visible"
            :key="p.code"
            class="lf-sso-btn"
            :data-provider="p.code.toLowerCase()"
            :href="sso.href(p.code)"
            :title="p.displayName"
            :aria-label="p.displayName"
          >
            <BrandIcon :code="p.code" :icon="p.icon" :size="32" />
          </a>
          <n-dropdown
            v-if="ssoSplit.overflow.length"
            trigger="click"
            :options="ssoOverflowOptions"
            @select="sso.selectOverflow"
          >
            <a
              class="lf-sso-btn lf-sso-more"
              href="javascript:void(0)"
              role="button"
              :title="t('login.moreMethods')"
              :aria-label="t('login.moreMethods')"
              @click.prevent
            >
              <AppIcon icon="ph:dots-three-bold" :size="18" />
            </a>
          </n-dropdown>
        </div>
      </template>
    </template>

    <!-- 页脚:版权(可选链接)+ 构建期版本号。皮肤自绘页脚时(如双栏)传 :show-footer="false" 关掉。 -->
    <footer v-if="showFooter" class="lf-foot">
      <span>
        © {{ year }}
        <a v-if="site.copyrightUrl" :href="site.copyrightUrl" target="_blank" rel="noopener">{{ site.copyright || site.title }}</a>
        <template v-else>{{ site.copyright || site.title }}</template>
      </span>
      <span v-if="appVersion" class="lf-ver">v{{ appVersion }}</span>
    </footer>

    <!-- 强制 MFA 未绑定(40020):遮罩 Modal,账密表单仍在底下;默认登录页不常驻绑定链接 -->
    <n-modal
      v-model:show="bindRequiredShow"
      preset="dialog"
      type="warning"
      :title="t('login.totpBindTitle')"
      :content="t('login.totpBindSub')"
      :positive-text="t('login.setupAuthenticator')"
      :negative-text="t('common.cancel')"
      @positive-click="goBindAuthenticator"
      @negative-click="closeBindRequired"
    />
    <!-- pending-link:登录后显式确认绑定,防静默抢绑 -->
    <n-modal
      v-model:show="pendingConfirmShow"
      preset="dialog"
      type="info"
      :title="t('oauth.pendingLinkConfirmTitle')"
      :content="
        t('oauth.pendingLinkConfirmContent', {
          name: pendingProviderLabel,
          identity: pendingConfirmIdentity,
          account: user.userInfo?.account ?? '',
        })
      "
      :positive-text="t('oauth.pendingLinkConfirmOk')"
      :negative-text="t('oauth.pendingLinkConfirmSkip')"
      :loading="pendingClaimBusy"
      :closable="false"
      :mask-closable="false"
      @positive-click="confirmPendingBind"
      @negative-click="skipPendingBind"
    />
  </div>
</template>

<style scoped>
/* 文字色默认跟随应用令牌;皮肤可通过 --lf-title / --lf-hint 覆盖(如极光深色皮肤强制浅色)。 */
.login-form {
  width: 100%;
}
.lf-pending-alert {
  margin-bottom: 16px;
  border-radius: 10px;
  text-align: left;
}
.lf-brand {
  display: flex;
  align-items: center;
  gap: 10px;
  margin-bottom: 18px;
}
/* 后台配置的品牌 logo:限高与内置矢量 logo 齐平,宽度自适应不变形 */
.lf-logo {
  height: 34px;
  width: auto;
  object-fit: contain;
  display: block;
}
.lf-word {
  font-size: 18px;
  font-weight: 700;
  letter-spacing: 0.2px;
  color: var(--lf-title, var(--color-text-primary));
}
.lf-title {
  font-size: var(--font-size-lg);
  font-weight: 600;
  margin: 0 0 22px;
  color: var(--lf-title, var(--color-text-primary));
}
/* 二次验证副标题:标题下的弱化说明行 */
.lf-hint-line {
  margin: -14px 0 18px;
  font-size: 13px;
  color: var(--lf-hint, var(--color-text-tertiary));
}
.row {
  margin: 4px 0 20px;
}
.lf-between {
  display: flex;
  align-items: center;
  justify-content: space-between;
}
/* 模式切换/重发:文字链接,复用主题色 */
.lf-link {
  border: 0;
  padding: 0;
  background: transparent;
  font-family: inherit;
  font-size: 13px;
  color: var(--lf-link, var(--color-primary));
  cursor: pointer;
  user-select: none;
}
.lf-link:hover {
  opacity: 0.85;
}
.lf-link-disabled {
  color: var(--lf-hint, var(--color-text-tertiary));
  cursor: default;
  pointer-events: none;
}
/* 验证码:输入框 + 可点击刷新的 SVG 图形(等高对齐) */
.lf-captcha {
  display: flex;
  gap: 10px;
  width: 100%;
  align-items: stretch;
}
.lf-captcha-error {
  width: 100%;
}
.lf-captcha-error :deep(.n-alert-body__content) {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-12);
}
.lf-captcha-retry {
  border: 0;
  padding: 0;
  background: transparent;
  color: var(--color-primary);
  cursor: pointer;
}
.lf-captcha-img {
  flex: 0 0 auto;
  height: 40px;
  min-width: 96px;
  padding: 0;
  border: 1px solid var(--lf-border, var(--color-border));
  border-radius: var(--radius-md);
  background: #fff;
  cursor: pointer;
  overflow: hidden;
  display: flex;
  align-items: center;
  justify-content: center;
}
.lf-captcha-img :deep(svg) {
  height: 100%;
  width: auto;
}
/* 发码按钮:与验证码图形同尺寸位,文字化 */
.lf-send-btn {
  flex: 0 0 auto;
  height: 40px;
  min-width: 96px;
  padding: 0 12px;
  border: 1px solid var(--lf-border, var(--color-border));
  border-radius: var(--radius-md);
  background: var(--color-fill);
  font-size: 13px;
  color: var(--lf-title, var(--color-text-secondary));
  cursor: pointer;
  transition:
    border-color var(--transition-fast),
    color var(--transition-fast);
}
.lf-send-btn:hover:not(:disabled) {
  border-color: var(--color-primary);
  color: var(--color-primary);
}
.lf-send-btn:disabled {
  opacity: 0.6;
  cursor: not-allowed;
}
.hero-btn {
  width: 100%;
  height: 48px;
  border: none;
  border-radius: var(--radius-md);
  color: #fff;
  font-size: var(--font-size-md);
  font-weight: 600;
  cursor: pointer;
  transition: transform var(--transition-fast);
}
.hero-btn:hover {
  transform: translateY(calc(var(--motion-distance) * -0.25));
}
.hero-btn:active {
  transform: scale(var(--motion-press-scale));
}
.hero-btn:disabled {
  opacity: 0.7;
  cursor: not-allowed;
}
.lf-dev-login {
  margin: 12px 0 0;
  text-align: center;
  font-size: var(--font-size-sm, 12px);
  color: var(--lf-hint, var(--color-text-secondary));
}
/* 第三方登录:分隔线 + 等宽按钮(设计稿 §Variant A) */
.lf-divider {
  display: flex;
  align-items: center;
  gap: 14px;
  margin: 24px 0 16px;
}
.lf-divider::before,
.lf-divider::after {
  content: '';
  flex: 1;
  height: 1px;
  background: var(--lf-border, var(--color-border));
}
.lf-divider span {
  font-size: 12px;
  color: var(--lf-hint, var(--color-text-tertiary));
}
.lf-sso {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 12px; /* 贴近 Gitee 一排小圆间距 */
}
/* Gitee 风:约 32px 圆标(原先 40 偏大) */
.lf-sso-btn {
  width: 32px;
  height: 32px;
  padding: 0;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  border: none;
  border-radius: 50%;
  background: transparent;
  color: inherit;
  text-decoration: none;
  cursor: pointer;
  overflow: hidden;
  box-sizing: border-box;
  flex-shrink: 0;
}
/* 不 hover 放大(Gitee 同款静态圆标) */
.lf-sso-btn:hover {
  text-decoration: none;
  color: inherit;
}
.lf-sso-btn:focus-visible {
  outline: 2px solid var(--color-primary);
  outline-offset: 2px;
}
.lf-sso-more {
  width: 32px;
  height: 32px;
  border: 1px solid var(--lf-border, var(--color-border));
  background: var(--color-fill, #f5f5f5);
  color: var(--color-text-tertiary, #999);
}
/* 页脚:版权 + 版本号,弱化色,与 SSO 区留白 */
.lf-foot {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 10px;
  margin-top: 24px;
  font-size: 12px;
  color: var(--lf-hint, var(--color-text-tertiary));
}
.lf-foot a {
  color: inherit;
  text-decoration: none;
}
.lf-foot a:hover {
  color: var(--color-primary);
}
.lf-ver {
  opacity: 0.75;
}
/* 品牌双栏只改变表单尺度，不改变认证状态与皮肤间的公共结构。 */
.login-form-brand .lf-title {
  font-size: 30px;
  line-height: 1.35;
  font-weight: 650;
  letter-spacing: -0.025em;
  margin-bottom: 12px;
}
.lf-welcome-sub {
  margin: 0 0 24px;
  color: var(--lf-hint, var(--color-text-secondary));
  font-size: 14px;
  line-height: 1.7;
}
.login-form-brand :deep(.n-form-item-feedback-wrapper) { min-height: 16px; }
.login-form-brand :deep(.n-form-item-label) { font-weight: 500; }
.login-form-brand .lf-captcha-img, .login-form-brand .lf-send-btn { height: 46px; }
.login-form-brand .hero-btn { height: 48px; }
.login-form-brand .lf-hint-line { margin-top: 0; }
.login-form-brand .lf-between { gap: 12px; flex-wrap: wrap; }
.login-form-brand .lf-captcha > :deep(.n-input) { min-width: 0; }
.hero-btn:focus-visible, .lf-link:focus-visible {
  outline: 2px solid var(--color-primary);
  outline-offset: 4px;
}
</style>
