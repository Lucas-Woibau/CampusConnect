document.addEventListener('change', (event) => {
  if (event.target.matches('[data-auto-submit="true"]')) {
    event.target.form.requestSubmit();
  }
});

document.addEventListener('submit', (event) => {
  const form = event.target;
  if (!(form instanceof HTMLFormElement)) return;
  if (form.method.toLowerCase() !== 'post' || form.dataset.allowResubmit === 'true') return;
  if (event.defaultPrevented) return;
  if (window.jQuery && window.jQuery(form).data('validator') && !window.jQuery(form).valid()) return;

  if (form.dataset.submitting === 'true') {
    event.preventDefault();
    return;
  }

  form.dataset.submitting = 'true';
  form.querySelectorAll('button[type="submit"], input[type="submit"]').forEach((button) => {
    button.disabled = true;
  });
});

const campusServiceWorker = 'serviceWorker' in navigator
  ? navigator.serviceWorker.register('/sw.js').catch(() => null)
  : Promise.resolve(null);
