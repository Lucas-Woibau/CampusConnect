(() => {
    const byId = (id) => document.getElementById(id);
    const root = byId('trip-call');
    const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const date = byId('call-date');
    const localDateFormat = new Intl.DateTimeFormat(undefined, {
        day: '2-digit', month: '2-digit', year: 'numeric', timeZone: 'UTC'
    });
    const filterToggle = byId('call-filter-toggle');
    const filters = byId('call-filters');
    const fields = [...filters.querySelectorAll('select')];
    const clear = byId('call-clear');
    const loadStatus = byId('call-load');
    const reload = byId('call-reload');
    const results = byId('call-results');
    const vehicle = byId('call-vehicle');
    const vehicleStatus = byId('call-vehicle-status');
    const vehicleRetry = byId('call-vehicle-retry');
    const copy = byId('call-copy');
    const pdf = byId('call-pdf');
    const pdfRetry = byId('call-pdf-retry');
    const exportStatus = byId('call-export-status');
    const fallback = byId('call-copy-fallback');
    const copyText = byId('call-copy-text');
    const announcement = byId('call-announcement');

    let data = JSON.parse(byId('trip-call-initial-state').textContent);
    let readController;
    let writes = Promise.resolve();
    let exporting = false;
    let copyTimer;
    let announceFrame;
    let vehiclePending = false;
    let listsDirty = false;
    let checks = [];

    function element(tag, text = '', className) {
        const node = document.createElement(tag);
        node.textContent = text;
        if (className) node.className = className;
        return node;
    }

    function setText(node, value) {
        if (node.textContent !== value) node.textContent = value;
    }

    function showText(node, text, error = false) {
        node.classList.toggle('trip-error', error);
        setText(node, text);
    }

    function announce(text) {
        announcement.textContent = '';
        cancelAnimationFrame(announceFrame);
        announceFrame = requestAnimationFrame(() => setText(announcement, text));
    }

    function button(text, action) {
        const node = element('button', text, 'trip-button');
        node.type = 'button';
        node.addEventListener('click', action);
        return node;
    }

    function selection() {
        return { date: date.value, ...Object.fromEntries(fields.map((field) => [field.name, field.value])) };
    }

    function scope() {
        const { instituicao, cidade, rota } = data.filters;
        return { date: data.date, instituicao, cidade, rota };
    }

    function url(path, params) {
        return path + '?' + new URLSearchParams(params);
    }

    function dateLabel(value) {
        return value.split('-').reverse().join('/');
    }

    function updateFilterControls() {
        const activeCount = fields.filter((field) => field.value).length;
        setText(filterToggle, activeCount ? `Filtros (${activeCount})` : 'Filtros');
        clear.hidden = !activeCount;
    }

    function clearFilters(event) {
        const fromFilters = event.currentTarget === clear;
        for (const field of fields) field.value = '';
        const focus = fromFilters || window.matchMedia('(min-width: 992px)').matches
            ? fields[0] : filterToggle;
        focus.focus({ preventScroll: true });
        void load();
    }

    function updateDateDisplay() {
        const display = byId('call-date-display');
        const formatted = dateLabel(date.value);
        display.dateTime = date.value;
        setText(display, formatted);
        display.hidden = !date.valueAsDate || localDateFormat.format(date.valueAsDate) === formatted;
    }

    function showResultCount() {
        if (results.hidden) return;
        showText(loadStatus, data.filters.activeCount
            ? `Exibindo ${data.filteredCounts.totalVisible} de ${data.tripSummary.totalDistinct} confirmados`
            : '');
    }

    function updateSummary() {
        const summary = data.tripSummary;
        const metrics = byId('call-summary');
        const suggested = summary.vehicleSource === 'suggested';
        const vehicleLabel = summary.vehicleCapacity ? summary.vehicleLabel
            : suggested ? 'Sem previsão' : 'Sem veículo definido';
        const origin = {
            suggested: 'Sugerido',
            auto_locked: `Confirmado automaticamente às ${data.outboundCutoffTime}`,
            manual: 'Definido pelo administrador'
        }[summary.vehicleSource];
        const details = [
            ...(origin && (!suggested || summary.vehicleCapacity) ? [origin] : []),
            ...(summary.vehicleCapacity ? [`${summary.returnCount}/${summary.vehicleCapacity} lugares na volta`] : []),
            summary.returnRemainingSeats === 1 ? '1 vaga livre' : `${summary.returnRemainingSeats} vagas livres`
        ];
        metrics.replaceChildren();
        for (const [label, value] of [['Ida', summary.outboundCount], ['Volta', summary.returnCount],
            ['Só volta', summary.returnOnlyCount], ['Veículo da viagem', vehicleLabel]]) {
            const metric = element('div');
            const valueNode = element('dd', value);
            if (label === 'Veículo da viagem') {
                for (const detail of details) valueNode.append(element('p', detail));
            }
            metric.append(element('dt', label), valueNode);
            metrics.append(metric);
        }
        byId('call-whole-trip').hidden = !data.filters.activeCount;
        setText(byId('call-checked'),
            `Conferidos: ${summary.outboundCheckedCount}/${summary.outboundCount} ida | ${summary.returnCheckedCount}/${summary.returnCount} volta`);

        setText(vehicle.options[1], `Van (${summary.vanMaxSeats} lugares)`);
        setText(vehicle.options[2], `Micro-ônibus (${summary.microbusMaxSeats} lugares)`);
        setText(vehicle.options[3], `Ônibus (${summary.busMaxSeats} lugares)`);
        if (!vehiclePending) vehicle.value = summary.vehicleSource === 'manual' ? summary.vehicleCode : 'auto';

        const warning = byId('call-capacity-warning');
        let warningText = '';
        if (!summary.vehicleCapacity && summary.returnCount) {
            warningText = summary.returnCount === 1
                ? 'Sem veículo definido. Há 1 confirmado na volta.'
                : `Sem veículo definido. Há ${summary.returnCount} confirmados na volta.`;
        } else if (summary.returnOverCapacityBy > 0) {
            const excess = summary.returnOverCapacityBy === 1 ? '1 passageiro' : `${summary.returnOverCapacityBy} passageiros`;
            warningText = `A volta tem ${summary.returnCount} confirmados para ${summary.vehicleCapacity} lugares. Excesso de ${excess}.`;
        }
        setText(warning, warningText);
        warning.hidden = !warningText;
    }

    function updateReturnOnly() {
        const { returnOnlyCount, returnOnlyCheckedCount } = data.tripSummary;
        const { returnOnlyVisible, returnOnlyCheckedVisible } = data.filteredCounts;
        const filtered = byId('call-return-filtered');
        const count = byId('call-return-count');
        const status = byId('call-return-status');
        filtered.hidden = !data.filters.activeCount || !returnOnlyCount;
        setText(filtered, `Só volta na viagem: ${returnOnlyCount}. Exibindo: ${returnOnlyVisible}.`);
        count.hidden = !returnOnlyVisible;
        setText(count, `${returnOnlyCheckedVisible} de ${returnOnlyVisible} conferidos na volta`);
        const allVisible = returnOnlyVisible > 0 && returnOnlyCheckedVisible === returnOnlyVisible;
        status.hidden = !allVisible;
        if (allVisible) {
            setText(status, returnOnlyCheckedCount === returnOnlyCount
                ? 'Todos os alunos de só volta foram conferidos.'
                : 'Todos os alunos de só volta exibidos foram conferidos.');
        }
    }

    function phone(item) {
        if (item.telefone && item.telefoneHref?.startsWith('tel:')) {
            const link = element('a', item.telefone, 'trip-phone');
            link.href = item.telefoneHref;
            link.setAttribute('aria-label', `Ligar para ${item.fullName}: ${item.telefone}`);
            return link;
        }
        return element('span', item.telefone || 'Telefone não informado', 'trip-person-info');
    }

    const items = () => [...data.returnOnlyItems, ...data.otherItems];
    const checkedField = (leg) => leg === 'outbound' ? 'outboundChecked' : 'returnChecked';

    function checkControl(item, leg, caption) {
        const wrapper = element('div', '', 'trip-check');
        const label = element('label');
        const box = element('input');
        box.type = 'checkbox';
        box.checked = item[checkedField(leg)];
        box.setAttribute('aria-label', `${caption}: ${item.fullName}`);
        const status = element('p', '', 'trip-message trip-support');
        status.id = `call-check-status-${item.entryId}-${leg}`;
        box.setAttribute('aria-describedby', status.id);
        const control = { box, status, entryId: item.entryId, leg, pending: false };
        const retry = button('Tentar novamente', () => {
            box.focus({ preventScroll: true });
            toggleCheck(control, control.desired, control.needsRead);
        });
        control.retry = retry;
        retry.hidden = true;
        box.addEventListener('change', () => toggleCheck(control, box.checked, control.needsRead));
        label.append(box, element('span', caption));
        wrapper.append(label, status, retry);
        checks.push(control);
        return wrapper;
    }

    function showEmpty(container, text, canClear = false) {
        container.append(element('p', text));
        if (canClear) container.append(button('Limpar filtros', clearFilters));
    }

    function renderLists() {
        const returnList = byId('call-return-items');
        const others = byId('call-others-items');
        const previousFocus = checks.find((control) => control.box === document.activeElement);
        const { returnOnlyItems, otherItems, tripSummary, filteredCounts, filters } = data;
        listsDirty = false;
        checks = [];
        returnList.replaceChildren();
        others.replaceChildren();

        if (!tripSummary.returnOnlyCount) {
            showEmpty(returnList, 'Ninguém confirmou só volta para esta data.');
        } else if (!returnOnlyItems.length) {
            showEmpty(returnList, 'Nenhum aluno de só volta corresponde aos filtros.', true);
        }
        for (const item of returnOnlyItems) {
            const row = element('article', '', 'trip-person');
            const name = element('h3', item.fullName, 'trip-person-name');
            if (item.addedAfterOutboundCutoff) {
                name.append(' ', element('span', `Após ${data.outboundCutoffTime}`, 'trip-tag'));
            }
            row.append(
                name,
                element('div', item.instituicao || 'Instituição não informada', 'trip-person-info'),
                element('div', item.cidade || 'Cidade não informada', 'trip-person-info'),
                element('div'),
                checkControl(item, 'return', 'Conferido na volta')
            );
            row.children[3].append(phone(item));
            returnList.append(row);
        }

        if (!tripSummary.totalDistinct) {
            showEmpty(others, 'Nenhum aluno confirmou para esta data.');
        } else if (!filteredCounts.totalVisible) {
            showEmpty(others, 'Nenhum aluno corresponde aos filtros.', true);
        } else if (!otherItems.length) {
            showEmpty(others, filters.activeCount ? 'Nenhum outro confirmado corresponde aos filtros.'
                : 'Todos os confirmados desta data estão em Só volta.');
        } else {
            renderTable(others, otherItems);
        }
        if (previousFocus) {
            const replacement = checks.find(({ entryId, leg }) =>
                entryId === previousFocus.entryId && leg === previousFocus.leg);
            (replacement?.box || date).focus({ preventScroll: true });
        }
    }

    function renderTable(container, rows) {
        const table = element('table', '', 'trip-table');
        table.setAttribute('role', 'table');
        table.setAttribute('aria-labelledby', 'call-others-title');
        const head = element('thead');
        head.setAttribute('role', 'rowgroup');
        const headers = element('tr');
        headers.setAttribute('role', 'row');
        for (const column of ['Nome', 'Instituição', 'Cidade', 'Telefone', 'Trajeto', 'Ida', 'Volta']) {
            const header = element('th', column);
            if (column === 'Trajeto') header.classList.add('trip-desktop-mode');
            header.scope = 'col';
            header.setAttribute('role', 'columnheader');
            headers.append(header);
        }
        head.append(headers);
        const body = element('tbody');
        body.setAttribute('role', 'rowgroup');
        for (const item of rows) {
            const row = element('tr', '', 'trip-person');
            row.setAttribute('role', 'row');
            const name = element('th', item.fullName, 'trip-person-name');
            name.scope = 'row';
            name.setAttribute('role', 'rowheader');
            name.append(element('span', item.modeLabel, 'trip-mobile-mode'));
            const institution = element('td', item.instituicao || 'Instituição não informada', 'trip-person-info');
            const city = element('td', item.cidade || 'Cidade não informada', 'trip-person-info');
            const telephone = element('td');
            telephone.append(phone(item));
            const mode = element('td', item.modeLabel, 'trip-desktop-mode');
            const outbound = element('td', '', 'trip-check-cell');
            const returning = element('td', '', 'trip-check-cell');
            const roundTrip = item.mode === 'round_trip';
            outbound.append(checkControl(item, 'outbound', roundTrip ? 'Ida (carteirinha)' : 'Ida'));
            if (roundTrip) {
                returning.append(checkControl(item, 'return', 'Volta'));
            } else {
                returning.textContent = 'Não se aplica';
                returning.classList.add('trip-not-applicable');
            }
            for (const cell of [institution, city, telephone, mode, outbound, returning]) cell.setAttribute('role', 'cell');
            row.append(name, institution, city, telephone, mode, outbound, returning);
            body.append(row);
        }
        table.append(head, body);
        container.append(table);
    }

    function updateExports() {
        const unavailable = results.hidden || !data.filteredCounts.totalVisible || exporting;
        for (const action of [copy, pdf, pdfRetry]) action.setAttribute('aria-disabled', String(unavailable));
    }

    function render() {
        results.hidden = false;
        results.setAttribute('aria-label', `Chamada de ${data.dateLabel}`);
        updateSummary();
        updateReturnOnly();
        renderLists();
        updateExports();
        showResultCount();
    }

    function applySnapshot(next) {
        const rowDetails = (state) => [...state.returnOnlyItems, ...state.otherItems].map(
            ({ outboundChecked, returnChecked, ...details }) => details
        );
        listsDirty ||= JSON.stringify(rowDetails(data)) !== JSON.stringify(rowDetails(next));
        data = next;
        updateSummary();
        updateReturnOnly();
        if (listsDirty && !checks.some((control) => control.pending)) {
            renderLists();
        } else {
            const byEntry = new Map(items().map((item) => [item.entryId, item]));
            for (const control of checks) {
                const item = byEntry.get(control.entryId);
                if (!control.pending && item) control.box.checked = item[checkedField(control.leg)];
            }
        }
        updateExports();
        showResultCount();
        if (!fallback.hidden) copyText.value = data.whatsappText;
    }

    async function getCallData(query, signal) {
        const response = await fetch(url('/Admin/Users/CallData', query), { signal, cache: 'no-store' });
        if (!response.ok || response.redirected) throw new Error('Falha ao carregar chamada.');
        return response.json();
    }

    async function load() {
        readController?.abort();
        updateFilterControls();
        updateDateDisplay();
        results.hidden = true;
        reload.hidden = true;
        updateExports();
        if (!date.reportValidity()) {
            showText(loadStatus, 'Escolha uma data para consultar a chamada.');
            return;
        }
        const query = selection();
        const controller = new AbortController();
        readController = controller;
        showText(loadStatus, `Carregando chamada de ${dateLabel(query.date)}…`);
        try {
            await finishWrites();
            if (controller.signal.aborted) return;
            const next = await getCallData(query, controller.signal);
            if (controller.signal.aborted) return;
            data = next;
            hideExportFeedback();
            showText(vehicleStatus, '');
            vehicleRetry.hidden = true;
            render();
            history.replaceState(null, '', url(window.location.pathname, query));
            if (document.activeElement === document.body && reload.dataset.focus === 'true') date.focus();
        } catch {
            if (controller.signal.aborted) return;
            showText(loadStatus, 'Não foi possível carregar a chamada.', true);
            reload.hidden = false;
            if (reload.dataset.focus === 'true') reload.focus();
        } finally {
            if (readController === controller) {
                readController = null;
                delete reload.dataset.focus;
            }
        }
    }

    async function post(path, payload) {
        const response = await fetch(path, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
            body: JSON.stringify(payload)
        });
        if (!response.ok || response.redirected) throw new Error('Falha ao salvar.');
        return response.json();
    }

    async function finishWrites() {
        let pending;
        do {
            pending = writes;
            await pending;
        } while (pending !== writes);
    }

    function toggleCheck(control, desired, needsRead) {
        if (control.pending || results.hidden) return;
        const { box, leg, entryId, status, retry } = control;
        const query = scope();
        const property = checkedField(leg);
        const wasFocused = document.activeElement === box;
        control.pending = true;
        box.checked = desired;
        box.disabled = true;
        retry.hidden = true;
        showText(status, 'Salvando…');
        announce('Salvando…');

        // Serializar os envios mantém os totais de uma resposta mais antiga fora da tela.
        writes = writes.then(async () => {
            const findItem = () => items().find((item) => item.entryId === entryId);
            try {
                if (needsRead) applySnapshot(await getCallData(query));
                const item = findItem();
                if (!item) throw new Error('Inscrição indisponível.');
                if (!needsRead || item[property] !== desired) {
                    const { instituicao, cidade, rota } = query;
                    const saved = await post('/Admin/Users/ToggleCheck', {
                        entryId, leg, checked: desired, instituicao, cidade, rota
                    });
                    item[property] = saved.checked;
                    data.tripSummary = saved.tripSummary;
                    data.filteredCounts = saved.filteredCounts;
                    updateSummary();
                    updateReturnOnly();
                }
                control.needsRead = false;
                showText(status, '');
                announce('Conferência salva.');
            } catch {
                control.desired = desired;
                control.needsRead = true;
                showText(status, 'Não foi possível salvar a conferência.', true);
                retry.hidden = false;
                announce(status.textContent);
            } finally {
                box.checked = findItem()?.[property] ?? !desired;
                box.disabled = false;
                control.pending = false;
                if (wasFocused && document.activeElement === document.body && !results.hidden) {
                    box.focus({ preventScroll: true });
                }
                if (listsDirty && retry.hidden && !checks.some((control) => control.pending)) renderLists();
            }
        });
    }

    function saveVehicle(vehicleCode, needsRead = false) {
        if (vehiclePending || results.hidden) return;
        const query = scope();
        const wasFocused = document.activeElement === vehicle;
        vehiclePending = true;
        vehicle.value = vehicleCode;
        vehicle.disabled = true;
        vehicleRetry.hidden = true;
        showText(vehicleStatus, 'Salvando…');
        announce('Salvando…');

        writes = writes.then(async () => {
            try {
                if (needsRead) applySnapshot(await getCallData(query));
                const summary = data.tripSummary;
                const savedCode = summary.vehicleSource === 'manual' ? summary.vehicleCode : 'auto';
                if (!needsRead || savedCode !== vehicleCode) {
                    const response = await post('/Admin/Users/SetTripVehicle', { ...query, vehicleCode });
                    applySnapshot(response.callData);
                }
                showText(vehicleStatus, 'Veículo da viagem atualizado.');
                announce(vehicleStatus.textContent);
            } catch {
                vehicleRetry.dataset.code = vehicleCode;
                showText(vehicleStatus, 'Não foi possível atualizar o veículo.', true);
                vehicleRetry.hidden = false;
                announce(vehicleStatus.textContent);
            } finally {
                vehiclePending = false;
                vehicle.disabled = false;
                updateSummary();
                if (wasFocused && document.activeElement === document.body && !results.hidden) {
                    vehicle.focus({ preventScroll: true });
                }
            }
        });
    }

    function hideExportFeedback() {
        window.clearTimeout(copyTimer);
        setText(copy, 'Copiar lista para WhatsApp');
        fallback.hidden = true;
        pdfRetry.hidden = true;
        showText(exportStatus, '');
    }

    async function exportList(kind) {
        if (copy.getAttribute('aria-disabled') === 'true') return;
        exporting = true;
        updateExports();
        hideExportFeedback();
        const query = scope();
        const queryKey = new URLSearchParams(query).toString();
        const selectionKey = new URLSearchParams(selection()).toString();
        const isCurrent = () => !results.hidden && new URLSearchParams(scope()).toString() === queryKey
            && new URLSearchParams(selection()).toString() === selectionKey;
        const status = (text, error = false) => {
            showText(exportStatus, text, error);
            announce(text);
        };

        try {
            await finishWrites();
            if (!isCurrent()) return;
            if (kind === 'copy') {
                try {
                    await navigator.clipboard.writeText(data.whatsappText);
                    if (!isCurrent()) return;
                    setText(copy, 'Copiado!');
                    announce('Copiado!');
                    copyTimer = window.setTimeout(() => setText(copy, 'Copiar lista para WhatsApp'), 2000);
                } catch {
                    if (!isCurrent()) return;
                    copyText.value = data.whatsappText;
                    fallback.hidden = false;
                    status('Não foi possível copiar automaticamente. Selecione e copie o texto abaixo.', true);
                }
                return;
            }

            status('Gerando PDF…');
            const response = await fetch(url('/Report/CallPdf', query), { cache: 'no-store' });
            if (!isCurrent()) return;
            if (response.status === 400) {
                const error = await response.json();
                if (error.code === 'empty_list') {
                    if (isCurrent()) status('Nenhum aluno exibido para gerar o PDF.', true);
                    return;
                }
            }
            if (!response.ok || response.redirected || !response.headers.get('Content-Type')?.includes('application/pdf')) {
                throw new Error('Falha ao gerar PDF.');
            }
            const blob = await response.blob();
            if (!isCurrent()) return;
            const objectUrl = URL.createObjectURL(blob);
            const link = element('a');
            link.href = objectUrl;
            link.download = `Chamada_${query.date}.pdf`;
            document.body.append(link);
            link.click();
            link.remove();
            window.setTimeout(() => URL.revokeObjectURL(objectUrl), 30000);
            status('PDF pronto.');
        } catch {
            if (isCurrent()) {
                status('Não foi possível gerar o PDF.', true);
                pdfRetry.hidden = false;
            }
        } finally {
            exporting = false;
            updateExports();
        }
    }

    filterToggle.addEventListener('click', () => {
        const open = filters.classList.toggle('is-open');
        filterToggle.setAttribute('aria-expanded', String(open));
    });
    clear.addEventListener('click', clearFilters);
    for (const field of [date, ...fields]) field.addEventListener('change', () => void load());
    reload.addEventListener('click', () => {
        reload.dataset.focus = 'true';
        void load();
    });
    vehicle.addEventListener('change', () => saveVehicle(vehicle.value));
    vehicleRetry.addEventListener('click', () => {
        vehicle.focus({ preventScroll: true });
        saveVehicle(vehicleRetry.dataset.code, true);
    });
    copy.addEventListener('click', () => void exportList('copy'));
    pdf.addEventListener('click', () => void exportList('pdf'));
    pdfRetry.addEventListener('click', () => {
        if (pdfRetry.getAttribute('aria-disabled') === 'true') return;
        pdf.focus({ preventScroll: true });
        void exportList('pdf');
    });
    byId('call-copy-select').addEventListener('click', () => {
        copyText.focus();
        copyText.select();
    });

    updateFilterControls();
    updateDateDisplay();
    render();
})();
