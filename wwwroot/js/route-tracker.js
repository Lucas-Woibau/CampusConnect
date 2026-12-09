(() => {
    const root = document.getElementById('route-tracker');
    const initialState = document.getElementById('route-tracker-initial-state');
    const home = root.closest('#trip-home');
    const operator = root.hasAttribute('data-route-operator');
    const find = (selector) => root.querySelector(selector);
    const today = home?.querySelector('#trip-today');
    const select = find('select');
    const options = find('[data-route-options]');
    const radios = find('[data-route-radios]');
    const date = find('[data-route-date]');
    const content = find('[data-route-content]');
    const routeHeading = find('[data-route-name]');
    const summary = find('[data-route-summary]');
    const order = find('[data-route-order]');
    const stops = find('[data-route-stops]');
    const stopSection = find('[data-route-stop-section]');
    const feedback = find('[data-route-feedback]');
    const announcement = find('[data-route-announcement]');
    const refreshButton = find('[data-route-refresh]');
    const primary = find('[data-route-primary]');
    const undo = find('[data-route-undo]');
    const release = find('[data-route-release]');
    const confirmation = find('#route-release-confirmation');
    const question = find('#route-release-question');
    const cancel = find('[data-route-cancel]');
    const confirm = find('[data-route-confirm]');
    const token = operator ? find('input[name="__RequestVerificationToken"]').value : null;
    const pollInterval = 25000;
    const emptyMessage = 'Nenhuma rota disponível para hoje.';
    const commands = [primary, undo, release, cancel, confirm];

    let state;
    let selectedName;
    let request;
    let timer;
    let readOnResume = false;
    let retryRead = false;
    let needsReload = false;
    let saving;
    let releaseTarget;
    let lastPrimaryTap = -Infinity;
    let stopSignature;
    let announceFrame;
    const renderedOptions = new Map();

    function element(tag, text = '', className) {
        const node = document.createElement(tag);
        node.textContent = text;
        if (className) node.className = className;
        return node;
    }

    function setText(node, text) {
        if (node.textContent !== text) node.textContent = text;
    }

    function announce(text) {
        announcement.textContent = '';
        window.cancelAnimationFrame(announceFrame);
        announceFrame = window.requestAnimationFrame(() => setText(announcement, text));
    }

    function message(text, { error = false, speak = false } = {}) {
        feedback.classList.toggle('trip-error', error);
        setText(feedback, text);
        if (speak) announce(text);
    }

    function showingToday() {
        return operator || today.getAttribute('aria-selected') === 'true';
    }

    function visible() {
        return showingToday() && !document.hidden;
    }

    function selectedRoute() {
        return state?.routes.find((route) => route.routeName === selectedName);
    }

    function isState(data) {
        return typeof data?.date === 'string' && Array.isArray(data.routes);
    }

    function accept(next) {
        if (!isState(next) || (state && next.date < state.date)) return false;
        state = next;
        if (!selectedRoute()) {
            const owned = operator && state.routes.find(
                (route) => route.isOwnedByCurrentUser && route.status !== 'completed'
            );
            selectedName = owned?.routeName
                || state.routes.find((route) => route.routeName === state.defaultRouteName)?.routeName
                || state.routes[0]?.routeName;
        }
        return true;
    }

    function routeStatus(route) {
        if (route.status === 'completed') return 'Concluída';
        if (route.isOwnedByCurrentUser) return 'Sua rota';
        return route.driverName ? `Em andamento com ${route.driverName}` : 'Livre';
    }

    function choose(routeName) {
        if (selectedName === routeName) return;
        selectedName = routeName;
        if (operator) closeConfirmation();
        if (!retryRead && !needsReload && !saving) message('');
        render(true);
    }

    function renderOptions() {
        const routes = state?.routes || [];
        const names = [...renderedOptions.keys()];
        if (routes.length !== names.length || routes.some((route, index) => route.routeName !== names[index])) {
            const hadRadioFocus = operator && radios.contains(document.activeElement);
            renderedOptions.clear();
            (operator ? radios : select).replaceChildren();
            for (const { routeName } of routes) {
                if (operator) {
                    const radio = element('input', '', 'form-check-input');
                    radio.type = 'radio';
                    radio.name = 'route-tracker-choice';
                    const label = element('label');
                    const text = element('span');
                    const status = element('span', '', 'd-block trip-support');
                    text.append(element('span', routeName), ' ', status);
                    label.append(radio, text);
                    radio.addEventListener('change', () => choose(routeName));
                    radios.append(label);
                    renderedOptions.set(routeName, { radio, status });
                } else {
                    const option = element('option', routeName);
                    option.value = routeName;
                    select.append(option);
                    renderedOptions.set(routeName, option);
                }
            }
            if (hadRadioFocus) renderedOptions.get(selectedName)?.radio.focus({ preventScroll: true });
        }

        if (operator) {
            options.hidden = !routes.length;
            for (const route of routes) {
                const { radio, status } = renderedOptions.get(route.routeName);
                radio.checked = route.routeName === selectedName;
                setText(status, routeStatus(route));
            }
        } else {
            select.value = selectedName || '';
        }
    }

    function renderStops(route) {
        const entries = (route?.stops || []).map((stop) => {
            const status = stop.state === 'departed' ? `Saiu às ${stop.departedTime}`
                : stop.state === 'next' ? 'Próxima parada' : 'Aguardando';
            const count = operator && stop.confirmedReturnCount != null
                ? (stop.confirmedReturnCount ? `${stop.confirmedReturnCount} na volta` : '0 alunos na volta')
                : '';
            return { name: stop.name, status, count, next: stop.state === 'next' };
        });
        const signature = JSON.stringify(entries);
        if (signature === stopSignature) return;
        stopSignature = signature;
        stops.replaceChildren();
        for (const { name, status, count, next } of entries) {
            const row = element('li');
            row.append(element(next ? 'strong' : 'span', name), element('span', status, 'trip-support'));
            if (count) {
                const number = element('span', count, 'trip-support');
                number.dataset.routeCount = '';
                row.append(number);
            }
            stops.append(row);
        }
    }

    function renderActions(route) {
        const mayOperate = state?.canOperate;
        const advance = mayOperate && route?.canAdvance && Number.isInteger(route.nextStopIndex) && route.nextStopName;
        const action = advance ? 'Advance' : mayOperate && route?.canClaim ? 'Claim' : '';
        const busyHere = saving && saving.routeName === selectedName;
        primary.dataset.action = action;
        primary.hidden = !action;
        undo.hidden = !(mayOperate && route?.canUndo);
        release.hidden = !(mayOperate && route?.canRelease);
        setText(primary, busyHere && saving.button === primary ? 'Salvando…'
            : advance ? `Saiu de ${route.nextStopName}` : 'Assumir rota');
        setText(undo, busyHere && saving.button === undo ? 'Salvando…' : 'Voltar 1 etapa');
        setText(confirm, busyHere && saving.button === confirm ? 'Salvando…' : 'Confirmar liberação');
        if (!confirmation.hidden && (release.hidden || releaseTarget !== releaseKey(route))) closeConfirmation();
        for (const button of commands) button.setAttribute('aria-disabled', String(Boolean(saving || needsReload)));
    }

    function render(speak = false) {
        const route = selectedRoute();
        const priorSummary = summary.textContent;
        const active = document.activeElement;
        renderOptions();
        content.hidden = !route;
        order.hidden = !route?.orderPendingConfirmation;
        setText(routeHeading, route?.routeName || '');
        setText(summary, route?.summaryText || '');
        renderStops(route);

        if (operator) {
            setText(date, state?.dateLabel ? `Hoje, ${state.dateLabel}` : '');
            date.hidden = !state?.dateLabel;
            stopSection.hidden = !route;
            renderActions(route);
        } else {
            // O select nativo pode truncar o rótulo comprido em janelas estreitas.
            routeHeading.hidden = !route || route.routeName.length < 30;
        }

        refreshButton.hidden = operator && !retryRead && !needsReload && (!state || Boolean(route));
        refreshButton.setAttribute('aria-disabled', String(Boolean(request || saving)));
        setText(refreshButton, request?.manual ? 'Atualizando…'
            : retryRead || needsReload || !route && state ? 'Tentar novamente' : 'Atualizar');

        if (operator && active !== document.body && active.closest('[hidden]')) {
            if (route) summary.focus({ preventScroll: true });
            else if (!refreshButton.hidden) refreshButton.focus({ preventScroll: true });
        }
        if (speak && route && priorSummary !== route.summaryText) announce(route.summaryText);
    }

    function stopPolling() {
        window.clearTimeout(timer);
    }

    function schedulePoll() {
        stopPolling();
        if (visible() && !operator) timer = window.setTimeout(refresh, pollInterval);
    }

    function redirectToAccount() {
        window.location.assign(operator ? '/Motorista/Rotas' : '/Account/Login?returnUrl=%2F');
    }

    async function refresh(manual = false) {
        if (!visible() || saving) return;
        if (request) {
            if (request.signal.aborted) readOnResume = true;
            return;
        }

        stopPolling();
        const controller = new AbortController();
        controller.manual = manual;
        request = controller;
        const recovering = needsReload;
        if (!state && !recovering) message('Carregando andamento da volta…', { speak: true });
        if (manual && state) announce('Atualizando…');
        render();
        let updated = false;

        try {
            const response = await fetch('/RouteTracker/State', {
                cache: 'no-store',
                credentials: 'same-origin',
                signal: controller.signal
            });
            if (controller.signal.aborted || !visible()) return;
            if (response.redirected) {
                redirectToAccount();
                return;
            }
            if (!response.ok) throw new Error('Falha ao consultar.');
            const next = await response.json();
            if (controller.signal.aborted || !visible()) return;
            if (!accept(next)) throw new Error('Estado inválido.');
            needsReload = false;
            retryRead = false;
            if (!state.routes.length) message(emptyMessage, { speak: true });
            else if (!recovering) message('');
            updated = true;
        } catch {
            if (controller.signal.aborted) return;
            retryRead = true;
            message('Não foi possível atualizar o andamento.', { error: true, speak: true });
        } finally {
            request = null;
            render(updated && Boolean(state?.routes.length) && !recovering);
            if (readOnResume && visible()) {
                readOnResume = false;
                void refresh();
            } else {
                schedulePoll();
            }
        }
    }

    function syncVisibility() {
        root.hidden = !showingToday();
        stopPolling();
        if (!visible()) {
            readOnResume = false;
            request?.abort();
        } else {
            void refresh();
        }
    }

    function closeConfirmation(restoreFocus = false) {
        confirmation.hidden = true;
        releaseTarget = null;
        release.setAttribute('aria-expanded', 'false');
        if (restoreFocus) release.focus({ preventScroll: true });
    }

    function releaseKey(route) {
        return JSON.stringify([state.date, route.routeName, route.driverName, route.isOwnedByCurrentUser]);
    }

    async function save(action, button) {
        if (saving || needsReload || button.hidden || !state?.canOperate) return;
        const route = selectedRoute();
        const payload = { routeName: route.routeName };
        if (action === 'Advance') payload.expectedStopIndex = route.nextStopIndex;
        const focused = document.activeElement === button;
        const fromConfirmation = button === confirm;
        let refreshNeeded = false;

        saving = { routeName: route.routeName, button };
        request?.abort();
        message('');
        render();
        announce('Salvando…');
        try {
            const response = await fetch('/RouteTracker/' + action, {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
                body: JSON.stringify(payload)
            });
            if (response.redirected) {
                redirectToAccount();
                return;
            }
            const result = await response.json();
            if (!response.ok && typeof result.message !== 'string') throw new Error('Falha ao gravar.');
            const accepted = accept(result.state);
            refreshNeeded = !accepted || result.code === 'invalid_route';
            if (result.message) message(result.message, { error: !response.ok, speak: true });
        } catch {
            refreshNeeded = true;
            message('Não foi possível confirmar a alteração.', { error: true, speak: true });
        } finally {
            // Relê uma operação incerta antes de oferecer outro comando.
            needsReload = refreshNeeded;
            saving = null;
            const restore = focused && selectedName === route.routeName && document.activeElement === button;
            if (fromConfirmation) closeConfirmation();
            render();
            if (restore && (fromConfirmation || button.hidden) && selectedRoute()) summary.focus({ preventScroll: true });
            if (refreshNeeded) void refresh();
        }
    }

    if (operator) {
        primary.addEventListener('click', (event) => {
            if (saving || needsReload || !primary.dataset.action) return;
            if (event.detail > 0) {
                const now = performance.now();
                if (event.detail > 1 || now - lastPrimaryTap < 350) return;
                lastPrimaryTap = now;
            }
            void save(primary.dataset.action, primary);
        });
        root.addEventListener('keydown', (event) => {
            if (event.repeat && ['Enter', ' '].includes(event.key) && commands.includes(event.target)) {
                event.preventDefault();
            }
        });
        undo.addEventListener('click', () => void save('Undo', undo));
        release.addEventListener('click', () => {
            if (saving || needsReload || release.hidden) return;
            const route = selectedRoute();
            setText(question, state.isAdmin && !route.isOwnedByCurrentUser
                ? `Liberar a rota ${route.routeName}, conduzida por ${route.driverName}?`
                : `Liberar a rota ${route.routeName} para outro motorista?`);
            releaseTarget = releaseKey(route);
            confirmation.hidden = false;
            release.setAttribute('aria-expanded', 'true');
            cancel.focus({ preventScroll: true });
        });
        cancel.addEventListener('click', () => {
            if (!saving) closeConfirmation(true);
        });
        confirm.addEventListener('click', () => void save('Release', confirm));
        root.addEventListener('keydown', (event) => {
            if (event.key !== 'Escape' || confirmation.hidden || saving) return;
            event.preventDefault();
            closeConfirmation(true);
        });
    } else {
        select.addEventListener('change', () => choose(select.value));
        home.addEventListener('trip-day-change', syncVisibility);
    }

    refreshButton.addEventListener('click', () => void refresh(true));
    document.addEventListener('visibilitychange', syncVisibility);

    accept(JSON.parse(initialState.textContent));
    root.hidden = !showingToday();
    render();
    if (state) {
        if (!state.routes.length) message(emptyMessage);
        schedulePoll();
    } else {
        void refresh();
    }
})();
