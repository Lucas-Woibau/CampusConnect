(() => {
    const byId = (id) => document.getElementById(id);
    const root = byId('trip-home');
    const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const tabs = [byId('trip-today'), byId('trip-tomorrow')];
    const dateLabel = byId('trip-home-date');
    const loadStatus = byId('trip-home-load');
    const reload = byId('trip-home-reload');
    const content = byId('trip-home-data');
    const heading = byId('trip-home-heading');
    const entry = byId('trip-home-entry');
    const message = byId('trip-home-message');
    const retryButton = byId('trip-home-retry');
    const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
    const modes = [
        ['round_trip', 'Ida e volta', 'Entregue a carteirinha ao motorista na ida.', 'canSelectRoundTrip'],
        ['outbound_only', 'Só ida', 'Seu nome entra apenas na ida.', 'canSelectOutboundOnly'],
        ['return_only', 'Só volta', 'O motorista confere seu nome na volta, sem a carteirinha da ida.', 'canSelectReturnOnly']
    ];
    const institutionColors = new Map([
        ['UENF', '#9ec5fe'], ['UNIVERSO', '#75b798'], ['IFF CENTRO', '#eaacb3'], ['IFF GUARUS', '#ffda6a']
    ]);

    let state = JSON.parse(byId('trip-home-initial-state').textContent);
    let selectedTab = 0;
    let readController;
    let writing;
    let refreshPending = false;
    let timer;
    let clock;
    let chart;
    let chartRequested = false;
    let retry;

    function element(tag, text, className) {
        const node = document.createElement(tag);
        node.textContent = text;
        if (className) node.className = className;
        return node;
    }

    function button(text, action, className = 'trip-button', key = '') {
        const node = element('button', text, className);
        node.type = 'button';
        node.dataset.focusKey = key;
        node.addEventListener('click', () => {
            if (!writing) action();
        });
        return node;
    }

    function say(text = '', error = false) {
        message.classList.toggle('trip-error', error);
        if (message.textContent !== text) message.textContent = text;
    }

    function showEntry(myEntry, cutoff) {
        const name = element('p', '');
        name.append(element('strong', myEntry.modeLabel));
        if (myEntry.addedAfterOutboundCutoff) name.append(' ', element('span', `Após ${cutoff}`, 'trip-tag'));
        const timestamp = myEntry.isUpdated
            ? `Atualizado em ${myEntry.updatedDate} às ${myEntry.updatedTime}.`
            : `Confirmado em ${myEntry.confirmedDate} às ${myEntry.confirmedTime}.`;
        entry.append(name, element('p', timestamp, 'trip-support'));
    }

    function renderEntry() {
        const focused = document.activeElement;
        const restoreFocus = entry.contains(focused);
        const { myEntry, phase, outboundCutoffTime, returnCutoffTime, returnDepartureTime, summary } = state;
        const paragraph = (text) => entry.append(element('p', text));

        entry.replaceChildren();
        heading.textContent = myEntry ? 'Seu nome está na lista' : 'Colocar nome na lista';
        if (phase === 'closed') {
            heading.textContent = `Lista de hoje encerrada às ${returnCutoffTime}`;
            if (myEntry) {
                entry.append(element('h3', 'Seu trajeto de hoje'));
                showEntry(myEntry, outboundCutoffTime);
            } else {
                paragraph('Você não colocou seu nome na lista de hoje.');
            }
            showTomorrow();
        } else if (phase === 'return_only') {
            if (myEntry && myEntry.mode !== 'return_only') heading.textContent = 'Seu trajeto de hoje';
            paragraph(`Retorno previsto por volta das ${returnDepartureTime}.`);
            if (myEntry) {
                showEntry(myEntry, outboundCutoffTime);
                if (myEntry.mode === 'return_only') {
                    paragraph(`Você pode remover seu nome até as ${returnCutoffTime}.`);
                } else {
                    paragraph(`A ida já saiu às ${outboundCutoffTime}. Para alterar seu trajeto, avise o motorista.`);
                }
            } else if (state.noTripToday || !summary.vehicleCapacity) {
                paragraph('Não há veículo definido para a viagem de hoje.');
                showTomorrow();
            } else if (state.returnFull) {
                paragraph(`A volta de hoje está lotada (${summary.returnCount}/${summary.vehicleCapacity} lugares).`);
                showTomorrow();
            } else {
                paragraph(`Veículo de hoje: ${summary.vehicleLabel} (${summary.vehicleCapacity} lugares).`);
                const seats = summary.returnRemainingSeats;
                paragraph(seats === 1 ? '1 vaga livre na volta.' : `${seats} vagas livres na volta.`);
                paragraph(`Você pode entrar até as ${returnCutoffTime}.`);
                showChoices();
            }
        } else {
            if (myEntry) {
                showEntry(myEntry, outboundCutoffTime);
                entry.append(element('h3', 'Alterar trajeto'));
            } else {
                paragraph(state.isTomorrow
                    ? `Escolha seu trajeto até amanhã às ${outboundCutoffTime}.`
                    : `Escolha seu trajeto até as ${outboundCutoffTime}.`);
            }
            showChoices();
        }

        if (state.canRemoveEntry) showRemoval();
        if (restoreFocus) {
            const sameButton = Array.from(entry.querySelectorAll('button')).find(
                (node) => node.dataset.focusKey === focused.dataset.focusKey && !node.closest('[hidden]')
            );
            (sameButton || heading).focus({ preventScroll: true });
        }
    }

    function showChoices() {
        const options = element('div', '', 'trip-options');
        for (const [mode, label, help, permission] of modes) {
            if (!state[permission]) continue;
            const selected = state.myEntry?.mode === mode;
            const choice = button(label, () => save({ date: state.selectedDate, mode }), 'trip-button trip-option', mode);
            choice.setAttribute('aria-pressed', String(selected));
            if (selected) choice.append(element('span', 'Selecionado', 'trip-tag'));
            choice.append(element('span', help, 'trip-support'));
            options.append(choice);
        }
        if (options.childElementCount) entry.append(options);
    }

    function showTomorrow() {
        entry.append(button('Ver lista de amanhã', () => chooseTab(1, true), 'trip-button', 'tomorrow'));
    }

    function showRemoval() {
        const wrapper = element('div', '', 'trip-options');
        const confirmation = element('div', '', 'trip-remove-confirmation');
        confirmation.id = 'trip-removal-confirmation';
        confirmation.hidden = true;
        const trigger = button('Remover meu nome da lista', () => {
            confirmation.hidden = !confirmation.hidden;
            trigger.setAttribute('aria-expanded', String(!confirmation.hidden));
            if (!confirmation.hidden) keep.focus();
        }, 'trip-button trip-text-action', 'remove');
        trigger.setAttribute('aria-expanded', 'false');
        trigger.setAttribute('aria-controls', confirmation.id);
        const keep = button('Manter meu nome', () => {
            confirmation.hidden = true;
            trigger.setAttribute('aria-expanded', 'false');
            trigger.focus();
        }, 'trip-button', 'keep');
        const remove = button('Remover meu nome', () => save({ date: state.selectedDate }), 'trip-button', 'confirm-remove');
        const buttons = element('div', '', 'trip-actions');
        buttons.append(keep, remove);
        confirmation.append(element('p', `Remover seu nome da lista de ${state.selectedDateShort}?`), buttons);
        wrapper.append(trigger, confirmation);
        entry.append(wrapper);
    }

    function renderSummary() {
        const { summary, outboundCutoffTime } = state;
        const summaryList = byId('trip-home-summary');
        summaryList.replaceChildren();
        for (const [label, value] of [['Ida', summary.outboundCount], ['Volta', summary.returnCount],
            ['Só volta', summary.returnOnlyCount]]) {
            const metric = element('div', '');
            metric.append(element('dt', label), element('dd', value));
            summaryList.append(metric);
        }

        const suggested = summary.vehicleSource === 'suggested';
        const vehicle = element('div', '');
        const vehicleValue = element('dd', summary.vehicleCapacity ? summary.vehicleLabel
            : suggested ? 'Sem previsão' : 'Sem veículo definido');
        const origin = {
            suggested: 'Sugerido',
            auto_locked: `Confirmado automaticamente às ${outboundCutoffTime}`,
            manual: 'Definido pelo administrador'
        }[summary.vehicleSource];
        if (origin && (!suggested || summary.vehicleCapacity)) vehicleValue.append(element('p', origin));
        if (summary.vehicleCapacity) {
            vehicleValue.append(element('p', `${summary.returnCount}/${summary.vehicleCapacity} lugares na volta`));
        }
        const seats = summary.returnRemainingSeats;
        vehicleValue.append(element('p', seats === 1 ? '1 vaga livre' : `${seats} vagas livres`));
        vehicle.append(element('dt', 'Veículo da viagem'), vehicleValue);
        summaryList.append(vehicle);
    }

    function institutionColor(name) {
        const normalized = name.normalize('NFC').toLocaleUpperCase('pt-BR');
        if (institutionColors.has(normalized)) return institutionColors.get(normalized);

        let hash = 0;
        for (const character of normalized) hash = (Math.imul(hash, 31) + character.codePointAt(0)) >>> 0;
        return `hsl(${hash % 360}, 55%, 67%)`;
    }

    function renderChart() {
        const frame = byId('trip-chart-frame');
        const total = byId('trip-home-chart-total');
        const legend = byId('trip-home-institutions');
        const count = state.summary.totalDistinct;
        const institutions = state.institutions.map(({ name, count }) => ({
            name: name?.trim() || 'Instituição não informada', count
        })).sort((a, b) => b.count - a.count || a.name.localeCompare(b.name, 'pt-BR'));
        total.textContent = count ? `Total de confirmados: ${count}` : 'Nenhum aluno confirmou para esta data.';
        legend.replaceChildren();
        legend.hidden = !count;
        frame.hidden = !count || !institutions.length || typeof window.Chart !== 'function';
        if (!count) {
            chart?.destroy();
            chart = null;
            return;
        }

        for (const institution of institutions) {
            legend.append(element('li', `${institution.name}: ${institution.count}`));
        }
        if (!institutions.length) return;
        if (typeof window.Chart !== 'function') {
            if (!chartRequested) {
                chartRequested = true;
                const script = document.createElement('script');
                script.src = '/lib/chartjs/chart.umd.min.js';
                script.addEventListener('load', renderChart, { once: true });
                document.head.append(script);
            }
            return;
        }
        const labels = institutions.map(({ name }) => name);
        const dataset = {
            data: institutions.map(({ count }) => count),
            backgroundColor: labels.map(institutionColor),
            borderColor: '#212529',
            borderWidth: 2
        };
        if (chart) {
            chart.data.labels = labels;
            chart.data.datasets[0] = dataset;
            chart.update('none');
        } else {
            chart = new window.Chart(byId('trip-chart'), {
                type: 'pie',
                data: { labels, datasets: [dataset] },
                options: {
                    animation: reducedMotion.matches ? false : { duration: 120 },
                    maintainAspectRatio: false,
                    plugins: { legend: { display: false } }
                }
            });
        }
    }

    function render() {
        content.hidden = false;
        dateLabel.textContent = state.selectedDateLabel;
        renderEntry();
        renderSummary();
        renderChart();
    }

    function setClock() {
        const localNow = Date.parse(state.serverNowLocal.slice(0, 19) + 'Z');
        clock = { localNow, observed: Date.now() };
        scheduleCutoff();
    }

    function scheduleCutoff() {
        window.clearTimeout(timer);
        const localNow = clock.localNow + Date.now() - clock.observed;
        const nextCutoff = [
            Date.parse(`${state.todayDate}T${state.outboundCutoffTime}:00Z`),
            Date.parse(`${state.todayDate}T${state.returnCutoffTime}:00Z`),
            Date.parse(`${state.tomorrowDate}T00:00:00Z`)
        ].find((time) => time > localNow);
        if (nextCutoff) {
            timer = window.setTimeout(() => {
                scheduleCutoff();
                revalidate();
            }, nextCutoff - localNow + 150);
        }
    }

    function requestedDate() {
        if (!selectedTab) return '';
        const localNow = new Date(clock.localNow + Date.now() - clock.observed);
        localNow.setUTCDate(localNow.getUTCDate() + 1);
        return localNow.toISOString().slice(0, 10);
    }

    async function readState(date, signal) {
        const query = date ? '?' + new URLSearchParams({ date }) : '';
        const response = await fetch('/TripList/State' + query, { signal, cache: 'no-store' });
        if (!response.ok || response.redirected) throw new Error('Falha ao carregar a lista.');
        return response.json();
    }

    async function load(showLoading, focusOnSuccess = null) {
        readController?.abort();
        const controller = new AbortController();
        readController = controller;
        reload.hidden = true;
        loadStatus.classList.remove('trip-error', 'visually-hidden');
        if (showLoading) {
            dateLabel.textContent = '';
            content.hidden = true;
            const targetDate = selectedTab ? requestedDate() : state.todayDate;
            loadStatus.textContent = `Carregando lista de ${targetDate.split('-').reverse().join('/')}…`;
        }
        try {
            await writing;
            if (controller.signal.aborted) return;
            const next = await readState(requestedDate(), controller.signal);
            if (controller.signal.aborted) return;
            if (next.selectedDate !== state.selectedDate) {
                retry = null;
                retryButton.hidden = true;
                say();
            }
            state = next;
            setClock();
            render();
            loadStatus.classList.toggle('visually-hidden', showLoading);
            loadStatus.textContent = showLoading ? state.selectedDateLabel : '';
            if (focusOnSuccess && document.activeElement === document.body) focusOnSuccess.focus({ preventScroll: true });
        } catch {
            if (controller.signal.aborted) return;
            loadStatus.classList.add('trip-error');
            loadStatus.textContent = 'Não foi possível carregar a lista.';
            reload.hidden = false;
            if (focusOnSuccess && document.activeElement === document.body) reload.focus({ preventScroll: true });
        } finally {
            if (readController === controller) readController = null;
        }
    }

    function chooseTab(index, focus = false) {
        if (focus) tabs[index].focus();
        if (selectedTab === index) return;
        selectedTab = index;
        for (const [tabIndex, tab] of tabs.entries()) {
            tab.setAttribute('aria-selected', String(tabIndex === index));
            tab.tabIndex = tabIndex === index ? 0 : -1;
        }
        byId('trip-day').setAttribute('aria-labelledby', tabs[index].id);
        root.dispatchEvent(new Event('trip-day-change'));
        say();
        retry = null;
        retryButton.hidden = true;
        void load(true);
    }

    function revalidate() {
        if (writing) {
            refreshPending = true;
        } else if (!readController) {
            void load(false);
        }
    }

    function save(payload, isRetry = false) {
        if (writing) return;
        readController?.abort();
        const activeTab = selectedTab;
        const removing = !payload.mode;
        const previousEntry = state.myEntry;
        retry = null;
        retryButton.hidden = true;
        for (const action of entry.querySelectorAll('button')) action.setAttribute('aria-disabled', 'true');
        say(removing ? 'Removendo seu nome…' : previousEntry ? 'Alterando trajeto…' : 'Colocando seu nome…');

        writing = (async () => {
            try {
                let result;
                if (isRetry) {
                    const saved = await readState(payload.date);
                    const alreadySaved = removing ? !saved.myEntry : saved.myEntry?.mode === payload.mode;
                    if (alreadySaved) {
                        const success = removing ? 'Seu nome foi removido da lista.' : saved.myEntry.addedAfterOutboundCutoff
                            ? 'Seu nome entrou na lista de volta.' : previousEntry ? 'Trajeto atualizado.' : 'Seu nome entrou na lista.';
                        result = { state: saved, message: success };
                    }
                }
                if (!result) {
                    const response = await fetch(removing ? '/TripList/Remove' : '/TripList/Confirm', {
                        method: 'POST',
                        credentials: 'same-origin',
                        headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
                        body: JSON.stringify(payload)
                    });
                    if (response.redirected || (!response.ok && response.status !== 409)) throw new Error('Falha ao salvar.');
                    result = await response.json();
                    result.conflict = response.status === 409;
                }
                if (selectedTab !== activeTab || content.hidden) return;
                state = result.state;
                setClock();
                render();
                const repeatsCard = result.conflict && entry.textContent.includes(result.message);
                if (repeatsCard) {
                    const repeated = [...entry.children].find((node) => node.textContent === result.message);
                    repeated?.remove();
                }
                say(result.message, result.conflict && !repeatsCard);
            } catch {
                if (selectedTab !== activeTab || content.hidden) return;
                say('Não foi possível confirmar a alteração.', true);
                retry = payload;
                retryButton.hidden = false;
            } finally {
                writing = null;
                for (const action of entry.querySelectorAll('button')) action.removeAttribute('aria-disabled');
                if (refreshPending) {
                    refreshPending = false;
                    revalidate();
                }
            }
        })();
    }

    for (const [index, tab] of tabs.entries()) {
        tab.addEventListener('click', () => chooseTab(index));
        tab.addEventListener('keydown', (event) => {
            const targets = { ArrowLeft: 1 - index, ArrowRight: 1 - index, Home: 0, End: 1 };
            if (!Object.hasOwn(targets, event.key)) return;
            event.preventDefault();
            chooseTab(targets[event.key], true);
        });
    }
    reload.addEventListener('click', () => void load(content.hidden, tabs[selectedTab]));
    retryButton.addEventListener('click', () => {
        if (!retry || retry.date !== state.selectedDate) return;
        heading.focus({ preventScroll: true });
        save(retry, true);
    });
    document.addEventListener('visibilitychange', () => {
        if (!document.hidden) revalidate();
    });
    reducedMotion.addEventListener('change', () => {
        if (!chart) return;
        chart.options.animation = reducedMotion.matches ? false : { duration: 120 };
        chart.update('none');
    });
    setClock();
    if (state.isToday) render();
    else void load(true);
})();
