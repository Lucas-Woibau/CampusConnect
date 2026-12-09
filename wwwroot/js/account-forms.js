(() => {
  const institution = document.getElementById('instituicaoSelect');
  const otherInstitution = document.getElementById('novaInstituicao');
  const otherInstitutionGroup = document.getElementById('outraInstituicaoDiv');
  const profileModal = document.getElementById('editProfileModal');

  function toggleOtherInstitution() {
    const isOther = institution.value === 'OUTRA';
    otherInstitutionGroup.hidden = !isOther;
    otherInstitution.disabled = !isOther;
    otherInstitution.required = isOther;

    if (!isOther) {
      otherInstitution.value = '';
    }
  }

  institution.addEventListener('change', toggleOtherInstitution);
  toggleOtherInstitution();

  if (profileModal) {
    profileModal.addEventListener('show.bs.modal', () => {
      const current = institution.dataset.currentInstitution ?? '';
      institution.value = current;
      if (institution.selectedIndex === -1 || current === 'OUTRA') {
        institution.value = 'OUTRA';
        otherInstitution.value = current === 'OUTRA' ? otherInstitution.defaultValue : current;
      }
      toggleOtherInstitution();
    });

    profileModal.addEventListener('hidden.bs.modal', () => {
      institution.form.reset();
      toggleOtherInstitution();
    });
  }

  const phone = institution.form.elements.namedItem('Telefone');
  phone.addEventListener('input', () => {
    const digits = phone.value.replace(/\D/g, '').slice(0, 11);
    let formatted = digits ? '(' + digits.slice(0, 2) : '';
    if (digits.length > 2) formatted += ') ' + digits.slice(2, 7);
    if (digits.length > 7) formatted += '-' + digits.slice(7);
    if (phone.value !== formatted) phone.value = formatted;
  });

  const period = institution.form.elements.namedItem('Periodo');
  period.addEventListener('input', () => {
    const digits = period.value.replace(/\D/g, '').slice(0, 3);
    const formatted = digits.length > 1 ? digits[0] + '/' + digits.slice(1) : digits;
    if (period.value !== formatted) period.value = formatted;
  });
})();
