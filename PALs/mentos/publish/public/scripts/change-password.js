document.addEventListener('DOMContentLoaded', () => {
    const form = document.getElementById('passwordChangeForm');
    const status = document.getElementById('passwordChangeStatus');
    const submit = form.querySelector('button[type="submit"]');
    const key = new URLSearchParams(window.location.search).get('shrededkey');

    if (!key) {
        status.textContent = 'This password change link is missing or invalid. Request a new link from the sign-in screen.';
        submit.disabled = true;
        return;
    }

    form.addEventListener('submit', async event => {
        event.preventDefault();
        status.textContent = '';
        const newPassword = form.elements.newPassword.value;
        if (newPassword !== form.elements.confirmPassword.value) {
            status.textContent = 'The passwords do not match.';
            return;
        }
        if (newPassword.length < 8 || !/[a-z]/.test(newPassword) || !/[A-Z]/.test(newPassword)
            || !/[0-9]/.test(newPassword) || !/[\p{P}\p{S}]/u.test(newPassword)) {
            status.textContent = 'Use at least 8 characters with uppercase, lowercase, a number, and a symbol.';
            return;
        }

        submit.disabled = true;
        try {
            const response = await fetch('/api/v1/auth/password/reset/confirm', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                credentials: 'same-origin',
                body: JSON.stringify({ shrededkey: key, newPassword })
            });
            const body = await response.json().catch(() => ({}));
            if (!response.ok)
                throw new Error(body?.error?.message || 'The password could not be changed.');

            form.reset();
            status.textContent = 'Your password has been changed. You can now sign in.';
            window.history.replaceState(null, '', '/pals/change');
        } catch (error) {
            status.textContent = error.message;
            submit.disabled = false;
        }
    });
});
