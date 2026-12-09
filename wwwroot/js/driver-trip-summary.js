(() => {
    const byId = (id) => document.getElementById(id);
    const refresh = byId('driver-summary-refresh');
    const status = byId('driver-summary-status');
    const vehicle = byId('driver-vehicle');
    const vehicleStatus = byId('driver-vehicle-status');
    const vehicleRetry = byId('driver-vehicle-retry');
    const capacityWarning = byId('driver-capacity-warning');
    const token = byId('route-tracker').querySelector('input[name="__RequestVerificationToken"]').value;
    const frame = byId('driver-chart-frame');
    const legend = byId('driver-trip-institutions');
    const institutionColors = new Map([
        ['UENF', '#9ec5fe'], ['UNIVERSO', '#75b798'], ['IFF CENTRO', '#eaacb3'], ['IFF GUARUS', '#ffda6a']
    ]);
    let chart;
    let chartRequested = false;
    let visibleInstitutions = [];
    let tripDate;
    let savedVehicleCode;
    let retryVehicleCode;

    function institutionColor(name) {
        const normalized = name.normalize('NFC').toLocaleUpperCase('pt-BR');
        if (institutionColors.has(normalized)) return institutionColors.get(normalized);

        let hash = 0;
        for (const character of normalized) hash = (Math.imul(hash, 31) + character.codePointAt(0)) >>> 0;
        return `hsl(${hash % 360}, 55%, 67%)`;
    }

    function renderChart() {
        frame.hidden = !visibleInstitutions.length || typeof window.Chart !== 'function';
        if (!visibleInstitutions.length) {
            chart?.destroy();
            chart = null;
            return;
        }
        if (frame.hidden) {
            if (chartRequested) return;
            chartRequested = true;
            const script = document.createElement('script');
            script.src = '/lib/chartjs/chart.umd.min.js';
            script.addEventListener('load', renderChart, { once: true });
            script.addEventListener('error', () => {
                chartRequested = false;
                script.remove();
            }, { once: true });
            document.head.append(script);
            return;
        }

        const labels = visibleInstitutions.map(({ name }) => name);
        const dataset = {
            data: visibleInstitutions.map(({ count }) => count),
            backgroundColor: labels.map(institutionColor),
            borderColor: '#212529',
            borderWidth: 2
        };
        if (chart) {
            chart.data.labels = labels;
            chart.data.datasets[0] = dataset;
            chart.update('none');
        } else {
            chart = new window.Chart(byId('driver-trip-chart'), {
                type: 'pie',
                data: { labels, datasets: [dataset] },
                options: {
                    animation: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? false : { duration: 120 },
                    maintainAspectRatio: false,
                    plugins: { legend: { display: false } }
                }
            });
        }
    }

    function renderSummary(summary) {
        byId('driver-trip-outbound').textContent = summary.outboundCount;
        byId('driver-trip-return').textContent = summary.returnCount;
        byId('driver-trip-return-only').textContent = summary.returnOnlyCount;
        byId('driver-trip-vehicle').textContent = summary.vehicleCapacity ? summary.vehicleLabel
            : summary.vehicleSource === 'suggested' ? 'Sem previsão' : 'Sem veículo definido';
        byId('driver-trip-summary').hidden = false;
        savedVehicleCode = summary.vehicleSource === 'manual' ? summary.vehicleCode : 'auto';
        vehicle.value = savedVehicleCode;

        const overCapacity = summary.returnOverCapacityBy;
        const excess = overCapacity === 1 ? '1 passageiro' : `${overCapacity} passageiros`;
        capacityWarning.hidden = !(overCapacity > 0);
        capacityWarning.textContent = capacityWarning.hidden ? ''
            : `A volta tem ${summary.returnCount} confirmados para ${summary.vehicleCapacity} lugares. Excesso de ${excess}.`;
    }

    function render({ selectedDate, todayDate, summary, institutions }) {
        if (!Number.isInteger(summary?.totalDistinct) || !Array.isArray(institutions)) {
            throw new Error('Resumo inválido');
        }
        const date = selectedDate || todayDate;
        if (tripDate !== date) {
            retryVehicleCode = undefined;
            vehicleRetry.hidden = true;
            vehicleStatus.textContent = '';
        }
        tripDate = date;
        renderSummary(summary);

        const count = summary.totalDistinct;
        byId('driver-trip-chart-total').textContent = count
            ? `Total de confirmados: ${count}` : 'Nenhum aluno confirmado hoje.';
        visibleInstitutions = count ? institutions.map(({ name, count }) => ({
            name: name?.trim() || 'Instituição não informada', count
        })).sort((a, b) => b.count - a.count || a.name.localeCompare(b.name, 'pt-BR')) : [];
        legend.replaceChildren(...visibleInstitutions.map(({ name, count }) => {
            const item = document.createElement('li');
            item.textContent = `${name}: ${count}`;
            return item;
        }));
        legend.hidden = !visibleInstitutions.length;
        renderChart();
    }

    async function saveVehicle(vehicleCode) {
        if (!tripDate || !vehicleCode || refresh.disabled) return;
        const restoreFocus = document.activeElement === vehicle || document.activeElement === vehicleRetry;
        vehicle.value = vehicleCode;
        vehicle.disabled = true;
        refresh.disabled = true;
        vehicleRetry.hidden = true;
        vehicleStatus.textContent = 'Salvando…';
        try {
            const response = await fetch('/Admin/Users/SetTripVehicle', {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
                body: JSON.stringify({ date: tripDate, vehicleCode })
            });
            if (!response.ok || response.redirected) throw new Error('Falha ao salvar o veículo');
            const { callData } = await response.json();
            renderSummary(callData.tripSummary);
            retryVehicleCode = undefined;
            vehicleStatus.textContent = 'Veículo da viagem atualizado.';
        } catch {
            vehicle.value = savedVehicleCode;
            retryVehicleCode = vehicleCode;
            vehicleRetry.hidden = false;
            vehicleStatus.textContent = 'Não foi possível atualizar o veículo da viagem.';
        } finally {
            vehicle.disabled = false;
            refresh.disabled = false;
            if (restoreFocus && document.activeElement === document.body) {
                (vehicleRetry.hidden ? vehicle : vehicleRetry).focus({ preventScroll: true });
            }
        }
    }

    vehicle.addEventListener('change', () => saveVehicle(vehicle.value));
    vehicleRetry.addEventListener('click', () => saveVehicle(retryVehicleCode));

    refresh.addEventListener('click', async () => {
        if (refresh.disabled) return;
        refresh.disabled = true;
        vehicle.disabled = true;
        vehicleRetry.disabled = true;
        status.textContent = 'Atualizando resumo…';
        try {
            const response = await fetch('/TripList/State', { cache: 'no-store' });
            if (!response.ok) throw new Error('Falha ao buscar o resumo');
            render(await response.json());
            status.textContent = 'Resumo atualizado.';
        } catch {
            status.textContent = 'Não foi possível atualizar o resumo. Tente novamente.';
        } finally {
            refresh.disabled = false;
            vehicle.disabled = !tripDate;
            vehicleRetry.disabled = false;
        }
    });

    try {
        render(JSON.parse(byId('driver-trip-initial-state').textContent));
        vehicle.disabled = !tripDate;
    } catch {
        status.textContent = 'Resumo indisponível. Use Atualizar resumo para tentar novamente.';
    }
})();
