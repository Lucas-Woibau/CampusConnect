(() => {
  const box = document.getElementById('push-alerts-box');
  if (!box) return;

  const toggle = document.getElementById('push-alerts-toggle');
  const install = document.getElementById('push-install');
  const status = document.getElementById('push-alerts-status');
  const csrf = document.querySelector('#trip-home input[name="__RequestVerificationToken"]')?.value;
  const ownerKey = 'campus-connect-push-account';
  const accountId = box.dataset.accountId;

  const messages = {
    active: 'Alertas ativos neste aparelho para a sua rota nos dias em que você confirmar a volta.',
    inactive: 'Receba aviso quando o ônibus sair de cada faculdade na sua rota (somente quando você confirmar a volta).',
    blocked: 'Notificações bloqueadas neste navegador. Libere nas configurações do site para ativar.',
    unavailable: 'Os alertas da volta estão indisponíveis no momento.'
  };

  let installPrompt;
  let pushManager;
  let applicationServerKey;
  let active = false;

  window.addEventListener('beforeinstallprompt', (event) => {
    event.preventDefault();
    installPrompt = event;
    install.hidden = false;
  });

  window.addEventListener('appinstalled', () => {
    installPrompt = null;
    install.hidden = true;
  });

  install.addEventListener('click', async () => {
    const prompt = installPrompt;
    if (!prompt) return;

    installPrompt = null;
    install.hidden = true;
    try {
      await prompt.prompt();
    } catch {
      // The browser may have withdrawn its offer to install.
    }
  });

  function urlBase64ToUint8Array(value) {
    const base64 = value.replace(/-/g, '+').replace(/_/g, '/');
    const padded = base64.padEnd(Math.ceil(base64.length / 4) * 4, '=');
    return Uint8Array.from(atob(padded), (character) => character.charCodeAt(0));
  }

  async function getActiveRegistration() {
    const registration = await campusServiceWorker;
    if (!registration || registration.active) return registration;

    let timer;
    try {
      return await Promise.race([
        navigator.serviceWorker.ready,
        new Promise((resolve) => { timer = setTimeout(() => resolve(null), 10000); })
      ]);
    } finally {
      clearTimeout(timer);
    }
  }

  function ownsSubscription() {
    try {
      return Boolean(accountId) && localStorage.getItem(ownerKey) === accountId;
    } catch {
      return false;
    }
  }

  function saveOwner() {
    try {
      if (active && accountId) {
        localStorage.setItem(ownerKey, accountId);
      } else if (ownsSubscription()) {
        localStorage.removeItem(ownerKey);
      }
    } catch {
      // Alert management is still available when storage is restricted.
    }
  }

  function renderState() {
    toggle.textContent = active ? 'Desativar alertas da volta' : 'Ativar alertas da volta';
    status.textContent = messages[active ? 'active' : 'inactive'];
    toggle.disabled = false;
  }

  async function updateSubscription(action, payload) {
    const response = await fetch('/Push/' + action, {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', RequestVerificationToken: csrf },
      body: JSON.stringify(payload)
    });
    if (response.status === 503) throw new Error(messages.unavailable);
    if (response.status === 429) throw new Error('Aguarde um pouco antes de tentar novamente.');
    if (!response.ok) throw new Error('Não foi possível alterar os alertas. Tente novamente.');
    const result = await response.json();
    if (result.subscribed !== (action === 'Subscribe')) {
      throw new Error('Não foi possível confirmar a alteração dos alertas. Tente novamente.');
    }
  }

  toggle.addEventListener('click', async () => {
    if (toggle.disabled || !pushManager) return;

    toggle.disabled = true;
    status.textContent = 'Salvando…';
    try {
      if (active) {
        const subscription = await pushManager.getSubscription();
        if (subscription) {
          await updateSubscription('Unsubscribe', { endpoint: subscription.endpoint });
          await subscription.unsubscribe().catch(() => false);
        }
        active = false;
      } else {
        // Calling subscribe directly on tap lets the browser ask for permission.
        const subscription = await pushManager.subscribe({ userVisibleOnly: true, applicationServerKey });
        const { endpoint, keys } = subscription.toJSON();
        await updateSubscription('Subscribe', { endpoint, keys: { p256dh: keys.p256dh, auth: keys.auth } });
        active = true;
      }
      saveOwner();
      renderState();
    } catch (error) {
      const blocked = Notification.permission === 'denied';
      status.textContent = blocked ? messages.blocked
        : error instanceof Error && [messages.unavailable, 'Aguarde um pouco antes de tentar novamente.'].includes(error.message)
          ? error.message : 'Não foi possível alterar os alertas. Tente novamente.';
      toggle.disabled = blocked;
    }
  });

  async function initialize() {
    if (!window.isSecureContext) {
      status.textContent = 'Os alertas exigem acesso seguro (HTTPS).';
      return;
    }

    const isiOS = /iPad|iPhone|iPod/i.test(navigator.userAgent)
      || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
    const installed = navigator.standalone || window.matchMedia('(display-mode: standalone)').matches;
    if (isiOS && !installed) {
      status.textContent = 'No iPhone, toque em Compartilhar e depois em Adicionar à Tela de Início para ativar os alertas.';
      return;
    }

    if (!('PushManager' in window) || !('Notification' in window) || !csrf) {
      status.textContent = 'Este navegador não oferece alertas da volta.';
      return;
    }
    if (Notification.permission === 'denied') {
      status.textContent = messages.blocked;
      return;
    }

    try {
      const response = await fetch('/Push/Status', { credentials: 'same-origin', cache: 'no-store' });
      if (!response.ok) throw new Error();
      const server = await response.json();
      if (!server.enabled || !server.vapidPublicKey) {
        status.textContent = messages.unavailable;
        return;
      }

      const registration = await getActiveRegistration();
      if (!registration?.pushManager) throw new Error();
      applicationServerKey = urlBase64ToUint8Array(server.vapidPublicKey);
      if (applicationServerKey.length !== 65 || applicationServerKey[0] !== 4) throw new Error();

      pushManager = registration.pushManager;
      const subscription = await pushManager.getSubscription();
      active = Boolean(subscription && server.activeDeviceCount > 0 && ownsSubscription());
      renderState();
    } catch {
      status.textContent = 'Não foi possível verificar os alertas. Recarregue a página para tentar novamente.';
    }
  }

  initialize();
})();
