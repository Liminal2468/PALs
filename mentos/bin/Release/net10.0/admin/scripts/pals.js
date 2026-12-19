document.addEventListener('DOMContentLoaded', async () => {
    const developerMount = window.location.pathname.startsWith('/admin') ? '/admin' : '';
    const developerRoute = path => `${developerMount}${path}`;
    const hostApiRoute = path => `${developerMount}/api${path}`;
    const root = document.getElementById('palRoot');
    const toggle = document.getElementById('darkToggle');
    const label = document.getElementById('modeLabel');
    const sidebarToggle = document.getElementById('sidebarToggle');
    const shell = document.querySelector('.shell');
    const content = document.querySelector('.content');
    const navItems = [...document.querySelectorAll('.nav-item')];
    let telemetryRefreshTimer = null;

    const keys = {
        profile: 'pals:profile',
        feedback: 'pals:feedback',
        votes: 'pals:feedbackVotes',
        requests: 'pals:sessionRequests',
        sessionStatuses: 'pals:sessionStatuses',
        tutorFavorites: 'pals:tutorFavorites'
    };

    function readStored(key, fallback) {
        const value = localStorage.getItem(key);
        if (value === null) return fallback;
        try {
            return JSON.parse(value);
        } catch (error) {
            console.error(`Unable to read saved PALs data for ${key}:`, error);
            throw new Error('Saved demo data could not be read. Clear the related browser storage entry and try again.');
        }
    }

    function saveStored(key, value) {
        localStorage.setItem(key, JSON.stringify(value));
    }

    function emit(name, detail) {
        window.dispatchEvent(new CustomEvent(name, { detail }));
    }

    function setFormStatus(element, message, isError = false) {
        if (!element) return;
        element.textContent = message;
        element.classList.toggle('form-status-error', isError);
    }

    function sparklineCoordinates(values) {
        const maximum = Math.max(1, ...values);
        return values.map((value, index) => ({
            x: values.length === 1 ? 80 : index * 160 / (values.length - 1),
            y: 22 - value / maximum * 20
        }));
    }

    async function userManagementRequest(path, options = {}) {
        const { headers = {}, ...requestOptions } = options;
        const response = await fetch(developerRoute(path), {
            cache: 'no-store',
            credentials: 'same-origin',
            ...requestOptions,
            headers: {
                Accept: 'application/json',
                ...(requestOptions.body ? { 'Content-Type': 'application/json' } : {}),
                ...headers
            }
        });
        const result = response.status === 204 ? {} : await response.json().catch(() => ({}));
        if (!response.ok) {
            throw new Error(result?.detail || result?.title || result?.error?.message || `HTTP ${response.status}`);
        }
        return result;
    }

    function updateHeader(profile) {
        const name = profile?.displayName || 'J. Mike';
        const section = profile?.section || 'Grade 12 - ITM302';
        const headerName = document.querySelector('.header-user .user-name');
        const headerRole = document.querySelector('.header-user .user-role');
        const avatar = document.querySelector('.header-user .avatar');
        if (headerName) headerName.textContent = name;
        if (headerRole) headerRole.textContent = `${profile?.grade || 'Grade 12'} - ${section}`;
        if (avatar) avatar.textContent = initials(name);
        document.querySelectorAll('[data-profile-name]').forEach(node => {
            node.textContent = name;
        });
    }

    function initials(name) {
        return name.trim().split(/\s+/).slice(0, 2).map(part => part[0] || '').join('').toUpperCase() || 'JM';
    }

    function setActivePage(pageUrl) {
        navItems.forEach(item => {
            const active = item.getAttribute('data-page') === pageUrl;
            item.classList.toggle('active', active);
            if (active) item.setAttribute('aria-current', 'page');
            else item.removeAttribute('aria-current');
        });
    }

    async function loadPage(pageUrl) {
        if (telemetryRefreshTimer !== null) {
            clearInterval(telemetryRefreshTimer);
            telemetryRefreshTimer = null;
        }
        try {
            const response = await fetch(pageUrl, { cache: 'no-store' });
            if (!response.ok) throw new Error(`Request failed with status ${response.status}.`);
            content.innerHTML = await response.text();
            setActivePage(pageUrl);
            initializeLoadedPage();
        } catch (error) {
            console.error('Failed to load page:', error);
            content.innerHTML = `<div style="padding:20px;color:var(--text-secondary)">
                <h3>Unable to load content</h3>
                <p>Make sure you are running PALs from a local web server, then try again.</p>
            </div>`;
        }
    }

    function initializeLoadedPage() {
        content.querySelectorAll('dialog.app-dialog').forEach(dialog => {
            if (dialog.dataset.backdropDismissBound) return;
            dialog.dataset.backdropDismissBound = 'true';
            dialog.addEventListener('click', event => {
                if (event.target === dialog) dialog.close();
            });
        });
        initializeHome();
        initializeTutors();
        initializeTutees();
        initializeSessions();
        initializeHelp();
        initializeFeedback();
        initializeProfile();
        initializeDeveloperSystem();
        void initializeDeveloperUsers();
        void initializeDeveloperDatabase();
        void initializeDeveloperResources();
        void initializeDeveloperRequests();
        void initializeDeveloperReports();
        void initializeDeveloperChat();
        void initializeTelemetry();
    }

    async function initializeDeveloperUsers() {
        const tableBody = content.querySelector('[data-student-users]');
        if (!tableBody) return;
        const status = content.querySelector('[data-student-user-status]');
        const filter = content.querySelector('[data-student-filter]');
        let users = [];
        try {
            const result = await userManagementRequest('/dev/users');
            users = Array.isArray(result?.items) ? result.items : [];
        } catch (error) {
            if (status) {
                status.textContent = `Student accounts could not be loaded: ${error.message}`;
                status.classList.add('form-status-error');
            }
            console.error('Unable to load student accounts:', error);
            return;
        }

        const render = () => {
            const term = filter?.value.trim().toLocaleLowerCase() || '';
            const visibleUsers = users.filter(user => [
                user?.id,
                user?.displayName,
                user?.email,
                ...(Array.isArray(user?.roles) ? user.roles : [])
            ].some(value => String(value ?? '').toLocaleLowerCase().includes(term)));
            const rows = visibleUsers.map(user => {
                const row = document.createElement('tr');
                const values = [
                    user?.id,
                    null,
                    user?.email,
                    Array.isArray(user?.roles) ? user.roles.join(', ') : 'student',
                    user?.accountStatus
                ];
                values.forEach((value, index) => {
                    const cell = document.createElement('td');
                    if (index === 1) {
                        const openButton = document.createElement('button');
                        openButton.type = 'button';
                        openButton.className = 'user-profile-link';
                        openButton.textContent = String(user?.displayName ?? '—');
                        openButton.addEventListener('click', () => void openUserProfile(user));
                        cell.append(openButton);
                    } else {
                        cell.textContent = String(value ?? '—');
                    }
                    row.append(cell);
                });
                return row;
            });
            tableBody.replaceChildren(...rows);
            if (status) {
                status.textContent = `${visibleUsers.length} of ${users.length} student account(s) shown.`;
                status.classList.remove('form-status-error');
            }
            if (users.length === 0) {
                const row = document.createElement('tr');
                const cell = document.createElement('td');
                cell.colSpan = 5;
                cell.textContent = 'No student accounts found.';
                row.append(cell);
                tableBody.replaceChildren(row);
            }
        };

        try {
            const templates = await Promise.all([
                '/components/usrprefs/modal.profile.html',
                '/components/warns/overlay.modal.profiledeletionwarn.html',
                '/compose/modal.composedemail.html'
            ].map(async path => {
                const response = await fetch(path, { cache: 'no-store' });
                if (!response.ok) throw new Error(`Could not load ${path} (HTTP ${response.status}).`);
                return response.text();
            }));
            content.insertAdjacentHTML('beforeend', templates.join('\n'));
        } catch (error) {
            if (status) {
                status.textContent = `Account controls could not be loaded: ${error.message}`;
                status.classList.add('form-status-error');
            }
            console.error('Unable to load student account controls:', error);
            render();
            return;
        }

        const profileDialog = content.querySelector('[data-user-profile-dialog]');
        const deletionDialog = content.querySelector('[data-user-deletion-dialog]');
        const emailDialog = content.querySelector('[data-user-email-dialog]');
        const controlStatus = profileDialog.querySelector('[data-user-control-status]');
        const profileRoleMode = profileDialog.querySelector('[data-user-role-mode]');
        const profileSave = profileDialog.querySelector('[data-user-profile-save]');
        const deleteOpen = profileDialog.querySelector('[data-user-delete-open]');
        const restoreButton = profileDialog.querySelector('[data-user-restore]');
        const emailOpen = profileDialog.querySelector('[data-user-email-open]');
        const deletionForm = deletionDialog.querySelector('[data-deletion-mfa-form]');
        const deletionMfaStatus = deletionDialog.querySelector('[data-deletion-mfa-status]');
        const deletionFinalStatus = deletionDialog.querySelector('[data-deletion-final-status]');
        const deletionCountdown = deletionDialog.querySelector('[data-deletion-countdown]');
        const deletionProceed = deletionDialog.querySelector('[data-deletion-proceed]');
        const emailForm = emailDialog.querySelector('[data-user-email-form]');
        const emailStatus = emailDialog.querySelector('[data-user-email-status]');
        const emailSend = emailDialog.querySelector('[data-user-email-send]');
        let selectedProfile = null;
        let originalRoleMode = null;
        let deletionChallenge = null;
        let deletionUnlockAt = 0;
        let deletionTimer = null;

        const setMessage = (element, message, isError = false) => {
            element.textContent = message;
            element.classList.toggle('form-status-error', isError);
        };
        const formatDate = value => {
            if (!value) return 'Not recorded';
            const date = new Date(value);
            return Number.isNaN(date.getTime()) ? 'Not recorded' : date.toLocaleString();
        };
        const updateListedUser = (id, update) => {
            const user = users.find(item => Number(item?.id) === Number(id));
            if (user) Object.assign(user, update);
            render();
        };
        const loadProfile = async id => userManagementRequest(`/dev/users/${encodeURIComponent(id)}/management-profile`);
        const showProfileStatus = (message, isError = false) => setMessage(controlStatus, message, isError);

        function renderRequests(requests) {
            const target = profileDialog.querySelector('[data-user-recent-requests]');
            if (requests === null) {
                const row = document.createElement('tr');
                const cell = document.createElement('td');
                cell.colSpan = 4;
                cell.textContent = 'Loading recent requests…';
                row.append(cell);
                target.replaceChildren(row);
                return;
            }
            const rows = (Array.isArray(requests) ? requests : []).map(request => {
                const row = document.createElement('tr');
                const dateCell = document.createElement('td');
                dateCell.textContent = formatDate(request?.createdAt);
                const subjectCell = document.createElement('td');
                const subject = document.createElement('strong');
                subject.textContent = String(request?.subject ?? '—');
                const topic = document.createElement('small');
                topic.textContent = String(request?.topic ?? '');
                subjectCell.append(subject, topic);
                const stateCell = document.createElement('td');
                stateCell.textContent = `${String(request?.status ?? '—')} · ${String(request?.preferredFormat ?? '—')}`;
                const bodyCell = document.createElement('td');
                bodyCell.className = 'user-request-body';
                bodyCell.textContent = String(request?.requestedHelp ?? '—');
                row.append(dateCell, subjectCell, stateCell, bodyCell);
                return row;
            });
            if (!rows.length) {
                const row = document.createElement('tr');
                const cell = document.createElement('td');
                cell.colSpan = 4;
                cell.textContent = 'No learning requests recorded.';
                row.append(cell);
                rows.push(row);
            }
            target.replaceChildren(...rows);
        }

        // Student profile dialog renderer: selected-user fields and controls.
        function renderProfile(profile) {
            selectedProfile = profile;
            const hasSavedParticipantRole = Array.isArray(profile.roles)
                && profile.roles.some(role => role === 'tutor' || role === 'tutee');
            originalRoleMode = hasSavedParticipantRole ? profile.roleMode : null;
            profileDialog.querySelector('[data-user-profile-title]').textContent = profile.displayName || 'Student profile';
            profileDialog.querySelector('[data-user-profile-email]').textContent = profile.email || '';
            profileDialog.querySelector('[data-user-profile-name]').textContent = profile.displayName || '—';
            profileDialog.querySelector('[data-user-profile-address]').textContent = profile.email || '—';
            profileDialog.querySelector('[data-user-profile-activity]').textContent = formatDate(profile.lastActivityAt);
            profileDialog.querySelector('[data-user-profile-created]').textContent = formatDate(profile.createdAt);

            const deletionFact = profileDialog.querySelector('[data-user-deletion-fact]');
            const deletionText = profileDialog.querySelector('[data-user-profile-deletion]');
            const isPending = Boolean(profile.deletionRequestedAt) && !profile.isAnonymized;
            if (profile.isAnonymized) {
                deletionFact.hidden = false;
                deletionText.textContent = `Anonymized ${formatDate(profile.anonymizedAt)}. Access cannot be restored.`;
            } else if (isPending) {
                const restoreDeadline = new Date(new Date(profile.deletionRequestedAt).getTime() + 30 * 24 * 60 * 60 * 1000);
                deletionFact.hidden = false;
                deletionText.textContent = `Disabled ${formatDate(profile.deletionRequestedAt)}; enable by ${formatDate(restoreDeadline)}.`;
            } else {
                deletionFact.hidden = true;
                deletionText.textContent = '';
            }

            renderRequests(profile.recentRequests);
            profileRoleMode.value = profile.roleMode || 'hybrid';
            const controlsLocked = profile.isAnonymized || isPending || profile.accountStatus !== 'active';
            profileRoleMode.disabled = controlsLocked;
            profileSave.disabled = controlsLocked;
            deleteOpen.hidden = isPending || profile.isAnonymized;
            deleteOpen.disabled = profile.accountStatus !== 'active';
            restoreButton.hidden = !isPending;
            restoreButton.disabled = false;
            emailOpen.disabled = profile.isAnonymized || profile.isDummy;
            emailOpen.title = profile.isDummy
                ? 'Dummy accounts do not have a deliverable mailbox.'
                : profile.isAnonymized
                    ? 'Anonymized accounts cannot be contacted.'
                    : '';

            const roleNote = profileDialog.querySelector('[data-user-role-note]');
            roleNote.textContent = profile.isAnonymized
                ? 'This account has been anonymized and cannot be changed.'
                : isPending
                    ? 'Re-enable the account before changing its roles.'
                    : profile.accountStatus !== 'active'
                        ? 'Only active accounts can begin deletion or change roles.'
                        : 'Saved roles are preselected. Hybrid is used when neither participant role is saved.';
            if (!profile.isAnonymized && !isPending && profile.accountStatus === 'active' && !profile.isDummy)
                showProfileStatus('Profile loaded.');
            else
                showProfileStatus(profile.isAnonymized ? 'Account anonymized.' : isPending ? 'Account is disabled during its recovery period.' : 'Account controls are limited.');
        }

        async function openUserProfile(user) {
            selectedProfile = user;
            showProfileStatus('Loading profile and recent requests…');
            profileSave.disabled = true;
            profileRoleMode.disabled = true;
            deleteOpen.disabled = true;
            deleteOpen.hidden = true;
            restoreButton.disabled = true;
            restoreButton.hidden = true;
            emailOpen.disabled = true;
            profileDialog.querySelector('[data-user-profile-title]').textContent = 'Loading student profile…';
            profileDialog.querySelector('[data-user-profile-email]').textContent = '';
            profileDialog.querySelector('[data-user-profile-name]').textContent = '—';
            profileDialog.querySelector('[data-user-profile-address]').textContent = '—';
            profileDialog.querySelector('[data-user-profile-activity]').textContent = '—';
            profileDialog.querySelector('[data-user-profile-created]').textContent = '—';
            renderRequests(null);
            if (!profileDialog.open) profileDialog.showModal();
            try {
                renderProfile(await loadProfile(user.id));
            } catch (error) {
                showProfileStatus(`Profile could not be loaded: ${error.message}`, true);
                console.error('Unable to load student management profile:', error);
            }
        }

        function clearDeletionTimer() {
            if (deletionTimer !== null) {
                clearInterval(deletionTimer);
                deletionTimer = null;
            }
        }

        function showDeletionStep(step) {
            deletionDialog.querySelectorAll('[data-deletion-step]').forEach(section => {
                section.hidden = section.dataset.deletionStep !== step;
            });
        }

        function closeDeletionDialog() {
            clearDeletionTimer();
            deletionChallenge = null;
            deletionUnlockAt = 0;
            deletionForm.reset();
            setMessage(deletionMfaStatus, '');
            setMessage(deletionFinalStatus, '');
            deletionProceed.disabled = true;
            showDeletionStep('warning');
            deletionDialog.close();
        }

        async function cancelDeletion() {
            if (deletionChallenge && selectedProfile) {
                try {
                    await userManagementRequest(`/dev/users/${encodeURIComponent(selectedProfile.id)}/deletion/cancel`, {
                        method: 'POST',
                        body: JSON.stringify({ challenge: deletionChallenge })
                    });
                    closeDeletionDialog();
                } catch (error) {
                    const visibleStatus = deletionDialog.querySelector('[data-deletion-step="confirm"]').hidden
                        ? deletionMfaStatus
                        : deletionFinalStatus;
                    setMessage(visibleStatus, `The challenge could not be revoked: ${error.message}. It expires shortly; retry cancel.`, true);
                    console.error('Unable to revoke account deletion challenge:', error);
                }
                return;
            }
            closeDeletionDialog();
        }

        const profileCloseButtons = profileDialog.querySelectorAll('[data-user-profile-close], [data-user-profile-cancel]');
        profileCloseButtons.forEach(button => button.addEventListener('click', () => profileDialog.close()));
        profileDialog.addEventListener('click', event => {
            if (event.target === profileDialog) profileDialog.close();
        });
        deletionDialog.querySelectorAll('[data-deletion-cancel], [data-user-deletion-close]')
            .forEach(button => button.addEventListener('click', () => void cancelDeletion()));
        deletionDialog.addEventListener('cancel', event => {
            event.preventDefault();
            void cancelDeletion();
        });
        deletionDialog.addEventListener('click', event => {
            if (event.target === deletionDialog) void cancelDeletion();
        });
        emailDialog.querySelectorAll('[data-user-email-close], [data-user-email-cancel]')
            .forEach(button => button.addEventListener('click', () => emailDialog.close()));
        emailDialog.addEventListener('click', event => {
            if (event.target === emailDialog) emailDialog.close();
        });

        filter?.addEventListener('input', render);
        profileSave.addEventListener('click', async () => {
            if (!selectedProfile || profileRoleMode.disabled) return;
            const roleMode = profileRoleMode.value;
            if (roleMode === originalRoleMode) {
                showProfileStatus('No role changes to save.');
                return;
            }
            profileSave.disabled = true;
            showProfileStatus('Saving account roles…');
            try {
                const result = await userManagementRequest(`/dev/users/${encodeURIComponent(selectedProfile.id)}/roles`, {
                    method: 'PATCH',
                    body: JSON.stringify({ roleMode })
                });
                originalRoleMode = result.roleMode;
                selectedProfile.roleMode = result.roleMode;
                selectedProfile.roles = result.roles;
                const user = users.find(item => Number(item?.id) === Number(selectedProfile.id));
                if (user) user.roles = result.roles;
                profileRoleMode.value = result.roleMode;
                showProfileStatus('Role changes saved.');
                render();
            } catch (error) {
                showProfileStatus(`Roles could not be saved: ${error.message}`, true);
                console.error('Unable to update student roles:', error);
            } finally {
                profileSave.disabled = profileRoleMode.disabled;
            }
        });

        emailOpen.addEventListener('click', () => {
            if (!selectedProfile || emailOpen.disabled) return;
            emailDialog.querySelector('[data-user-email-recipient]').value = selectedProfile.email || '';
            emailForm.reset();
            emailDialog.querySelector('[data-user-email-recipient]').value = selectedProfile.email || '';
            setMessage(emailStatus, '');
            emailDialog.showModal();
        });
        emailForm.addEventListener('submit', async event => {
            event.preventDefault();
            if (!selectedProfile) return;
            const formData = new FormData(emailForm);
            emailSend.disabled = true;
            setMessage(emailStatus, 'Sending email through SES…');
            try {
                await userManagementRequest(`/dev/users/${encodeURIComponent(selectedProfile.id)}/email`, {
                    method: 'POST',
                    body: JSON.stringify({
                        subject: String(formData.get('subject') || ''),
                        body: String(formData.get('body') || '')
                    })
                });
                setMessage(emailStatus, 'Email sent to the saved account address.');
                emailForm.elements.body.value = '';
            } catch (error) {
                setMessage(emailStatus, `Email could not be sent: ${error.message}`, true);
                console.error('Unable to send student email:', error);
            } finally {
                emailSend.disabled = false;
            }
        });

        deleteOpen.addEventListener('click', () => {
            if (!selectedProfile || deleteOpen.disabled) return;
            deletionDialog.querySelector('[data-user-deletion-name]').textContent = selectedProfile.displayName || selectedProfile.email;
            showDeletionStep('warning');
            deletionDialog.showModal();
        });
        deletionDialog.querySelector('[data-deletion-continue]').addEventListener('click', () => {
            showDeletionStep('mfa');
            deletionDialog.querySelector('[name="code"]').focus();
        });
        deletionForm.addEventListener('submit', async event => {
            event.preventDefault();
            if (!selectedProfile) return;
            const code = String(new FormData(deletionForm).get('code') || '');
            const submit = deletionForm.querySelector('[type="submit"]');
            submit.disabled = true;
            setMessage(deletionMfaStatus, 'Verifying authenticator code…');
            try {
                const result = await userManagementRequest(`/dev/users/${encodeURIComponent(selectedProfile.id)}/deletion/challenge`, {
                    method: 'POST',
                    body: JSON.stringify({ code })
                });
                deletionChallenge = result.challenge;
                deletionUnlockAt = Date.now() + 10_000;
                showDeletionStep('confirm');
                setMessage(deletionFinalStatus, '');
                const updateCountdown = () => {
                    const seconds = Math.max(0, Math.ceil((deletionUnlockAt - Date.now()) / 1000));
                    deletionProceed.disabled = seconds > 0;
                    deletionCountdown.textContent = seconds > 0
                        ? `Confirming becomes available in ${seconds} second${seconds === 1 ? '' : 's'}.`
                        : 'The delay has passed. You may confirm account deletion.';
                    if (seconds === 0) clearDeletionTimer();
                };
                updateCountdown();
                clearDeletionTimer();
                deletionTimer = window.setInterval(updateCountdown, 250);
            } catch (error) {
                setMessage(deletionMfaStatus, `MFA verification failed: ${error.message}`, true);
                console.error('Unable to verify deletion MFA:', error);
            } finally {
                submit.disabled = false;
            }
        });
        deletionProceed.addEventListener('click', async () => {
            if (!selectedProfile || !deletionChallenge || deletionProceed.disabled) return;
            deletionProceed.disabled = true;
            setMessage(deletionFinalStatus, 'Disabling account and revoking active sessions…');
            try {
                await userManagementRequest(`/dev/users/${encodeURIComponent(selectedProfile.id)}/deletion/confirm`, {
                    method: 'POST',
                    body: JSON.stringify({ challenge: deletionChallenge })
                });
                deletionChallenge = null;
                closeDeletionDialog();
                updateListedUser(selectedProfile.id, { accountStatus: 'disabled' });
                renderProfile(await loadProfile(selectedProfile.id));
            } catch (error) {
                setMessage(deletionFinalStatus, `Deletion could not be confirmed: ${error.message}`, true);
                deletionProceed.disabled = Date.now() < deletionUnlockAt;
                console.error('Unable to confirm student deletion:', error);
            }
        });
        restoreButton.addEventListener('click', async () => {
            if (!selectedProfile) return;
            restoreButton.disabled = true;
            showProfileStatus('Re-enabling account…');
            try {
                await userManagementRequest(`/dev/users/${encodeURIComponent(selectedProfile.id)}/restore`, { method: 'POST' });
                updateListedUser(selectedProfile.id, { accountStatus: 'active' });
                renderProfile(await loadProfile(selectedProfile.id));
                showProfileStatus('Account access restored.');
            } catch (error) {
                showProfileStatus(`Account could not be enabled: ${error.message}`, true);
                console.error('Unable to restore student account:', error);
            } finally {
                restoreButton.disabled = false;
            }
        });

        render();
    }

    async function initializeDeveloperSystem() {
        const target = content.querySelector('[data-system-algorithms]');
        if (!target) return;
        try {
            const response = await fetch(developerRoute('/dev/system/matching-algorithms'), { cache: 'no-store' });
            if (!response.ok) throw new Error(`HTTP ${response.status}`);
            const result = await response.json();
            const algorithms = Array.isArray(result?.data) ? result.data : [];
            if (!algorithms.length) throw new Error('No matching algorithms are available.');
            let activeAlgorithmId = result.activeAlgorithmId || algorithms.find(item => item.isActive)?.id;

            const form = document.createElement('form');
            form.className = 'app-form';
            const label = document.createElement('label');
            label.textContent = 'Active matching algorithm';
            const select = document.createElement('select');
            select.name = 'algorithmId';
            select.required = true;
            algorithms.forEach(algorithm => {
                const option = document.createElement('option');
                option.value = algorithm.id;
                option.textContent = `${algorithm.name}${algorithm.isDefault ? ' (default)' : ''}`;
                option.title = algorithm.description || algorithm.name;
                select.append(option);
            });
            select.value = activeAlgorithmId || '';
            label.append(select);

            const status = document.createElement('p');
            status.className = 'form-status';
            status.setAttribute('role', 'status');
            status.setAttribute('aria-live', 'polite');
            status.textContent = `${algorithms.length} algorithm(s) available.`;

            const submit = document.createElement('button');
            submit.type = 'submit';
            submit.className = 'btn-primary';
            submit.textContent = 'Apply algorithm';
            submit.disabled = !select.value;
            select.addEventListener('change', () => { submit.disabled = select.value === activeAlgorithmId; });
            form.append(label, status, submit);
            form.addEventListener('submit', async event => {
                event.preventDefault();
                submit.disabled = true;
                status.classList.remove('form-status-error');
                status.textContent = 'Saving algorithm selection...';
                try {
                    const update = await fetch(developerRoute('/dev/system/matching-algorithms/active'), {
                        method: 'PUT',
                        credentials: 'same-origin',
                        headers: { 'Content-Type': 'application/json' },
                        body: JSON.stringify({ algorithmId: select.value })
                    });
                    const body = await update.json().catch(() => ({}));
                    if (!update.ok) throw new Error(body?.error?.message || `HTTP ${update.status}`);
                    activeAlgorithmId = select.value;
                    status.textContent = `Active algorithm: ${algorithms.find(item => item.id === select.value)?.name || select.value}.`;
                    submit.disabled = true;
                } catch (error) {
                    status.textContent = `Unable to save algorithm selection: ${error.message}`;
                    status.classList.add('form-status-error');
                    submit.disabled = false;
                }
            });

            target.replaceChildren();
            target.append(form);
        } catch (error) {
            target.textContent = `Matching algorithm configuration could not be loaded: ${error.message}`;
            console.error('Unable to load matching algorithm configuration:', error);
        }
    }

    async function initializeTelemetry() {
        const metricsTarget = content.querySelector('[data-telemetry-metrics]');
        const healthTarget = content.querySelector('[data-telemetry-health]');
        const trafficTarget = content.querySelector('[data-telemetry-traffic]');
        const telemetryStatus = content.querySelector('[data-telemetry-status]');
        if (!metricsTarget || !healthTarget || !trafficTarget) return;

        const components = [
            ['components/telemetry/metric-cards.html', metricsTarget],
            ['components/telemetry/health-table.html', healthTarget],
            ['components/telemetry/traffic-table.html', trafficTarget],
        ];
        await Promise.all(components.map(async ([path, target]) => {
            const componentPath = developerMount ? `${developerMount}/${path}` : path;
            const response = await fetch(componentPath, { cache: 'no-store' });
            if (!response.ok) throw new Error(`Telemetry component failed: ${response.status}`);
            target.innerHTML = await response.text();
        })).catch(error => console.error('Unable to load telemetry components:', error));

        const healthStatus = content.querySelector('[data-telemetry-health-status]');
        const healthTime = content.querySelector('[data-telemetry-health-time]');
        const databaseValue = content.querySelector('[data-telemetry-value="database"]');
        const databaseDetail = content.querySelector('[data-telemetry-detail="database"]');
        const refresh = content.querySelector('[data-telemetry-refresh]');
        const refreshRate = content.querySelector('[data-telemetry-refresh-rate]');
        if (!healthStatus || !databaseValue) return;

        const names = ['reads', 'writes', 'incoming', 'outgoing'];
        const telemetryHistory = Object.fromEntries(names.map(name => [name, []]));
        const supportedRefreshRates = [300, 1000, 5000];
        let lastTelemetryErrorMessage = null;

        const refreshRateLabel = () =>
            refreshRate?.selectedOptions[0]?.textContent?.trim() || '1s';

        const checkHealth = async () => {
            healthStatus.removeAttribute('data-status');
            healthStatus.textContent = 'Checking…';
            try {
                const response = await fetch(developerRoute('/db/health'), { cache: 'no-store' });
                if (!response.ok) throw new Error(`HTTP ${response.status}`);
                const result = await response.json();
                const alive = result?.status === 'alive' || result?.status === 'ready';
                healthStatus.dataset.status = alive ? 'alive' : 'error';
                healthStatus.textContent = alive ? 'Alive' : 'Unavailable';
                databaseValue.textContent = alive ? 'Alive' : 'Down';
                if (databaseDetail) databaseDetail.textContent = alive ? 'API health endpoint responded' : 'API health endpoint failed';
            } catch (error) {
                healthStatus.dataset.status = 'error';
                healthStatus.textContent = 'Unavailable';
                databaseValue.textContent = 'Down';
                if (databaseDetail) databaseDetail.textContent = `API health endpoint failed: ${error.message}`;
                console.error('Unable to check database health:', error);
            }
            if (healthTime) healthTime.textContent = new Date().toLocaleTimeString();
        };

        let isRefreshingTelemetry = false;
        const refreshTelemetry = async () => {
            if (isRefreshingTelemetry) return;
            isRefreshingTelemetry = true;
            try {
                const response = await fetch(hostApiRoute('/telemetry'), { cache: 'no-store' });
                const result = await response.json();
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);

                const metrics = Object.fromEntries(names.map(name => {
                    const summary = result?.[name];
                    if (!Number.isSafeInteger(summary?.count) || summary.count < 0)
                        throw new Error(`Invalid ${name} telemetry count.`);
                    if (summary.averageMilliseconds !== null
                        && (typeof summary.averageMilliseconds !== 'number'
                            || !Number.isFinite(summary.averageMilliseconds)
                            || summary.averageMilliseconds < 0))
                        throw new Error(`Invalid ${name} telemetry duration.`);
                    return [name, summary];
                }));
                const capturedAt = new Date(result.capturedAt);
                if (Number.isNaN(capturedAt.getTime()) || !Number.isSafeInteger(result.windowSeconds))
                    throw new Error('Invalid telemetry timestamp or time window.');

                for (const name of names) {
                    const summary = metrics[name];
                    const countTarget = trafficTarget.querySelector(`[data-telemetry-graph-value="${name}"]`);
                    const latencyTarget = trafficTarget.querySelector(`[data-telemetry-latency="${name}"]`);
                    const graph = trafficTarget.querySelector(`[data-telemetry-graph="${name}"]`);
                    const line = graph?.querySelector(`[data-telemetry-line="${name}"]`);
                    const point = graph?.querySelector(`[data-telemetry-point="${name}"]`);
                    if (!countTarget || !latencyTarget || !graph || !line || !point)
                        throw new Error(`Telemetry display is missing the ${name} metric.`);

                    countTarget.textContent = `${summary.count} ${summary.count === 1 ? 'call' : 'calls'}`;
                    latencyTarget.textContent = summary.averageMilliseconds === null
                        ? 'No recent calls'
                        : `${summary.averageMilliseconds.toFixed(1)} ms average`;

                    const samples = telemetryHistory[name];
                    samples.push(summary.count);
                    if (samples.length > 60) samples.shift();
                    const coordinates = sparklineCoordinates(samples);
                    const points = coordinates.map(({ x, y }) => `${x.toFixed(1)},${y.toFixed(1)}`).join(' ');
                    const latestPoint = coordinates[coordinates.length - 1];
                    line.setAttribute('points', points);
                    point.setAttribute('cx', latestPoint.x.toFixed(1));
                    point.setAttribute('cy', latestPoint.y.toFixed(1));
                    const metricLabel = graph.closest('tr')?.querySelector('th')?.textContent?.trim() || name;
                    graph.setAttribute(
                        'aria-label',
                        `${metricLabel}: ${summary.count} calls in the last ${result.windowSeconds} seconds; trend across ${samples.length} updates`
                    );

                    if (name === 'reads' || name === 'writes' || name === 'incoming') {
                        const cardName = name === 'incoming' ? 'requests' : name;
                        const cardValue = metricsTarget.querySelector(`[data-telemetry-value="${cardName}"]`);
                        const cardDetail = metricsTarget.querySelector(`[data-telemetry-detail="${cardName}"]`);
                        if (cardValue) cardValue.textContent = String(summary.count);
                        if (cardDetail) {
                            cardDetail.textContent = summary.averageMilliseconds === null
                                ? `No calls in the last ${result.windowSeconds} seconds`
                                : `${summary.averageMilliseconds.toFixed(1)} ms average · last ${result.windowSeconds} seconds`;
                        }
                    }
                }

                lastTelemetryErrorMessage = null;
                if (telemetryStatus) {
                    telemetryStatus.removeAttribute('data-status');
                    telemetryStatus.textContent = `Rolling ${result.windowSeconds} seconds · updated ${capturedAt.toLocaleTimeString()} · every ${refreshRateLabel()}`;
                }
            } catch (error) {
                const message = error instanceof Error ? error.message : String(error);
                if (telemetryStatus) {
                    telemetryStatus.dataset.status = 'error';
                    telemetryStatus.textContent = `Telemetry unavailable: ${message} · retrying every ${refreshRateLabel()}`;
                }
                if (lastTelemetryErrorMessage !== message) {
                    console.error('Unable to load request telemetry:', error);
                    lastTelemetryErrorMessage = message;
                }
            } finally {
                isRefreshingTelemetry = false;
            }
        };

        const scheduleTelemetryRefresh = () => {
            if (telemetryRefreshTimer !== null) clearInterval(telemetryRefreshTimer);
            const requestedRate = Number(refreshRate?.value ?? 1000);
            const interval = supportedRefreshRates.includes(requestedRate) ? requestedRate : 1000;
            if (refreshRate && interval !== requestedRate) refreshRate.value = '1000';
            telemetryRefreshTimer = setInterval(() => void refreshTelemetry(), interval);
        };

        refresh?.addEventListener('click', () => {
            void checkHealth();
            void refreshTelemetry();
        });
        refreshRate?.addEventListener('change', () => {
            scheduleTelemetryRefresh();
            void refreshTelemetry();
        });
        await checkHealth();
        await refreshTelemetry();
        scheduleTelemetryRefresh();
    }

    async function initializeDeveloperDatabase() {
        const page = content.querySelector('[data-database-page]');
        if (!page) return;
        const status = page.querySelector('[data-database-status]');
        const detail = page.querySelector('[data-database-detail]');
        const engine = page.querySelector('[data-database-engine]');
        const version = page.querySelector('[data-database-version]');
        const tableCount = page.querySelector('[data-database-table-count]');
        const checkedAt = page.querySelector('[data-database-checked-at]');
        const tableBody = page.querySelector('[data-database-tables]');
        const errorMessage = page.querySelector('[data-database-error]');
        const browser = page.querySelector('[data-database-browser]');
        const selectedTable = page.querySelector('[data-database-selected-table]');
        const pageSummary = page.querySelector('[data-database-page-summary]');
        const pageNumber = page.querySelector('[data-database-page-number]');
        const browserError = page.querySelector('[data-database-browser-error]');
        const browserHead = page.querySelector('[data-database-columns]');
        const browserBody = page.querySelector('[data-database-rows]');
        const previousPage = page.querySelector('[data-database-previous]');
        const nextPage = page.querySelector('[data-database-next]');
        const refresh = content.querySelector('[data-database-refresh]');
        if (!status || !tableBody || !refresh || !browser || !browserHead || !browserBody) return;

        let currentTable = '';
        let currentTablePage = 1;
        let tableRequestId = 0;

        const showTable = async (tableName, requestedPage) => {
            const requestId = ++tableRequestId;
            currentTable = tableName;
            currentTablePage = requestedPage;
            browser.hidden = false;
            selectedTable.textContent = tableName;
            pageSummary.textContent = 'Loading rows…';
            pageNumber.textContent = '—';
            browserError.hidden = true;
            previousPage.disabled = true;
            nextPage.disabled = true;
            browser.scrollIntoView({ behavior: 'smooth', block: 'start' });
            try {
                const endpoint = developerRoute(`/dev/database/tables/${encodeURIComponent(tableName)}?page=${requestedPage}`);
                const response = await fetch(endpoint, { cache: 'no-store' });
                const result = await response.json().catch(() => ({}));
                if (requestId !== tableRequestId) return;
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                const data = result?.data;
                if (!data || !Array.isArray(data.columns) || !Array.isArray(data.rows) || typeof data.totalRows !== 'number')
                    throw new Error('The table response was invalid.');

                currentTablePage = data.page;
                selectedTable.textContent = data.name;
                browserHead.replaceChildren();
                const headingRow = document.createElement('tr');
                for (const column of data.columns) {
                    const heading = document.createElement('th');
                    heading.scope = 'col';
                    heading.textContent = column.name;
                    heading.title = `${column.dataType}${column.isNullable ? ' · nullable' : ' · required'}`;
                    headingRow.append(heading);
                }
                browserHead.append(headingRow);
                browserBody.replaceChildren();

                if (data.rows.length === 0) {
                    const row = document.createElement('tr');
                    const cell = document.createElement('td');
                    cell.colSpan = Math.max(1, data.columns.length);
                    cell.textContent = 'This table has no rows on this page.';
                    row.append(cell);
                    browserBody.append(row);
                }

                for (const values of data.rows) {
                    const row = document.createElement('tr');
                    for (const column of data.columns) {
                        const cell = document.createElement('td');
                        const value = values[column.name];
                        cell.textContent = value === null || value === undefined
                            ? 'NULL'
                            : typeof value === 'object' ? JSON.stringify(value) : String(value);
                        row.append(cell);
                    }
                    browserBody.append(row);
                }

                const totalPages = Math.max(1, Math.min(1000, Math.ceil(data.totalRows / data.pageSize)));
                pageSummary.textContent = `${Number(data.totalRows).toLocaleString()} rows · ordered by primary key${data.totalRows > data.pageSize * 1000 ? ' · browsing capped at 25,000 rows' : ''}${data.activityColumn ? ` · activity timestamp: ${data.activityColumn} (UTC)` : ''}`;
                pageNumber.textContent = `Page ${data.page} of ${totalPages}`;
                previousPage.disabled = data.page <= 1;
                nextPage.disabled = data.page >= totalPages;
            } catch (error) {
                if (requestId !== tableRequestId) return;
                browserHead.replaceChildren();
                browserBody.replaceChildren();
                pageSummary.textContent = 'Table rows could not be loaded.';
                browserError.textContent = `Unable to inspect ${tableName}: ${error.message}`;
                browserError.hidden = false;
                console.error('Unable to inspect developer database table:', error);
            }
        };

        const createActivityLink = table => {
            const link = document.createElement('a');
            link.className = 'database-activity-link';
            link.href = '#database-browser';
            link.dataset.databaseTable = table.name;
            const values = Array.isArray(table.recentActivity)
                ? table.recentActivity.map(value => Math.max(0, Number(value) || 0))
                : null;

            if (values?.length) {
                const points = sparklineCoordinates(values)
                    .map(({ x, y }) => `${x.toFixed(1)},${y.toFixed(1)}`)
                    .join(' ');
                const total = values.reduce((sum, value) => sum + value, 0);
                const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
                const line = document.createElementNS('http://www.w3.org/2000/svg', 'polyline');
                svg.classList.add('database-sparkline');
                svg.setAttribute('viewBox', '0 0 160 24');
                svg.setAttribute('role', 'img');
                svg.setAttribute('aria-label', `Activity over the last 14 days by ${table.activityColumn}`);
                line.setAttribute('points', points);
                svg.append(line);
                const count = document.createElement('span');
                count.className = 'database-activity-total';
                count.textContent = total.toLocaleString();
                link.setAttribute('aria-label', `Inspect ${table.name}; ${count.textContent} records by ${table.activityColumn} over the last 14 days`);
                link.title = `Last 14 days by ${table.activityColumn} (UTC)`;
                link.append(svg, count);
            } else {
                const unavailable = document.createElement('span');
                unavailable.className = 'database-activity-empty';
                unavailable.textContent = 'View table';
                link.setAttribute('aria-label', `Inspect ${table.name}; no indexed activity timestamp is available`);
                link.append(unavailable);
            }
            return link;
        };

        const loadOverview = async () => {
            refresh.disabled = true;
            status.removeAttribute('data-status');
            status.textContent = 'Checking…';
            detail.textContent = 'Running a live database query';
            errorMessage.hidden = true;
            try {
                const response = await fetch(developerRoute('/dev/database'), { cache: 'no-store' });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                if (!result?.data || !Array.isArray(result.data.tables) || typeof result.data.tableCount !== 'number')
                    throw new Error('The database overview response was invalid.');

                status.dataset.status = 'alive';
                status.textContent = 'Connected';
                detail.textContent = 'Live query completed successfully';
                engine.textContent = result.data.engine || 'MariaDB / MySQL';
                version.textContent = result.data.serverVersion || 'Version unavailable';
                tableCount.textContent = Number(result.data.tableCount).toLocaleString();
                checkedAt.textContent = `Checked ${new Date(result.data.checkedAt).toLocaleTimeString()}`;
                tableBody.replaceChildren();

                if (result.data.tables.length === 0) {
                    const row = document.createElement('tr');
                    const emptyCell = document.createElement('td');
                    emptyCell.colSpan = 3;
                    emptyCell.textContent = 'No browseable tables were reported.';
                    row.append(emptyCell);
                    tableBody.append(row);
                    return;
                }

                for (const table of result.data.tables) {
                    const row = document.createElement('tr');
                    const nameCell = document.createElement('th');
                    const countCell = document.createElement('td');
                    const activityCell = document.createElement('td');
                    nameCell.scope = 'row';
                    nameCell.textContent = table.name || 'Unknown table';
                    countCell.textContent = table.estimatedRows === null
                        ? '—'
                        : Number(table.estimatedRows).toLocaleString();
                    activityCell.append(createActivityLink(table));
                    row.append(nameCell, countCell, activityCell);
                    tableBody.append(row);
                }
            } catch (error) {
                status.dataset.status = 'error';
                status.textContent = 'Unavailable';
                detail.textContent = 'The live database query failed';
                tableBody.replaceChildren();
                const row = document.createElement('tr');
                const errorCell = document.createElement('td');
                errorCell.colSpan = 3;
                errorCell.textContent = 'Database overview could not be loaded.';
                row.append(errorCell);
                tableBody.append(row);
                errorMessage.textContent = `Unable to load database overview: ${error.message}`;
                errorMessage.hidden = false;
                console.error('Unable to load developer database overview:', error);
            } finally {
                refresh.disabled = false;
            }
        };

        refresh.addEventListener('click', loadOverview);
        tableBody.addEventListener('click', event => {
            const link = event.target.closest('[data-database-table]');
            if (!link) return;
            event.preventDefault();
            void showTable(link.dataset.databaseTable, 1);
        });
        previousPage?.addEventListener('click', () => {
            if (currentTable && currentTablePage > 1) void showTable(currentTable, currentTablePage - 1);
        });
        nextPage?.addEventListener('click', () => {
            if (currentTable) void showTable(currentTable, currentTablePage + 1);
        });
        await loadOverview();
    }

    async function initializeDeveloperResources() {
        const page = content.querySelector('[data-resources-page]');
        if (!page) return;
        const tableBody = page.querySelector('[data-resource-rows]');
        const search = page.querySelector('[data-resource-search]');
        const statusFilter = page.querySelector('[data-resource-status-filter]');
        const status = page.querySelector('[data-resources-status]');
        const errorMessage = page.querySelector('[data-resources-error]');
        const refresh = content.querySelector('[data-resources-refresh]');
        const addButton = page.querySelector('[data-resource-add]');
        const editor = page.querySelector('[data-resource-editor]');
        const editorForm = page.querySelector('[data-resource-editor-form]');
        const deleteDialog = page.querySelector('[data-resource-delete-dialog]');
        const deleteForm = page.querySelector('[data-resource-delete-form]');
        if (!tableBody || !search || !statusFilter || !status || !refresh
            || !addButton || !editor || !editorForm || !deleteDialog || !deleteForm) return;

        let resources = [];
        let deleteTarget = null;
        const request = async (path, options = {}) => {
            const response = await fetch(developerRoute(path), { cache: 'no-store', ...options });
            const result = await response.json().catch(() => ({}));
            if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
            return result;
        };
        const closeEditor = () => editor.close();
        const openEditor = resource => {
            editorForm.reset();
            editorForm.elements.resourceId.value = resource?.id || '';
            editorForm.elements.owner.value = document.querySelector('.header-user .user-name')?.textContent || '';
            editorForm.elements.title.value = resource?.title || '';
            editorForm.elements.description.value = resource?.description || '';
            editorForm.elements.resourceUrl.value = resource?.resource_url || '';
            editorForm.elements.resourceType.value = resource?.resource_type || 'auto';
            editorForm.elements.visibility.value = resource?.visibility === 'community' ? 'public' : resource?.visibility || 'private';
            editorForm.elements.status.value = resource?.status || 'active';
            page.querySelector('[data-resource-editor-title]').textContent = resource ? 'Edit resource' : 'Add resource';
            page.querySelector('[data-resource-editor-save]').textContent = resource ? 'Save changes' : 'Post & save';
            page.querySelector('[data-resource-file-field]').hidden = Boolean(resource);
            page.querySelector('[data-resource-url-field]').hidden = Boolean(resource?.downloadable);
            setFormStatus(editorForm.querySelector('[data-resource-editor-status]'), '');
            editor.showModal();
            editorForm.elements.title.focus();
        };
        const openDeleteDialog = resource => {
            deleteTarget = resource;
            deleteForm.reset();
            page.querySelector('[data-resource-delete-instruction]').textContent =
                `This permanently removes “${resource.title}” and its uploaded file, if any.`;
            setFormStatus(deleteForm.querySelector('[data-resource-delete-status]'), '');
            deleteDialog.showModal();
            deleteForm.elements.confirmationName.focus();
        };

        const updateCounts = () => {
            const counts = {
                total: resources.length,
                pending: resources.filter(resource => resource.moderation_status === 'pending').length,
                visible: resources.filter(resource => resource.moderation_status === 'visible').length,
                other: resources.filter(resource => ['flagged', 'removed'].includes(resource.moderation_status)).length
            };
            Object.entries(counts).forEach(([key, count]) => {
                const target = page.querySelector(`[data-resource-count="${key}"]`);
                if (target) target.textContent = count.toLocaleString();
            });
        };

        const renderResources = () => {
            const query = search.value.trim().toLocaleLowerCase();
            const moderationStatus = statusFilter.value;
            const filtered = resources.filter(resource => {
                const matchesStatus = moderationStatus === 'all' || resource.moderation_status === moderationStatus;
                const searchable = [resource.title, resource.description, resource.owner_name, resource.resource_type]
                    .filter(value => typeof value === 'string').join(' ').toLocaleLowerCase();
                return matchesStatus && searchable.includes(query);
            });
            tableBody.replaceChildren();

            if (filtered.length === 0) {
                const row = document.createElement('tr');
                const emptyCell = document.createElement('td');
                emptyCell.colSpan = 9;
                emptyCell.textContent = resources.length === 0
                    ? 'No resources have been submitted yet.'
                    : 'No resources match these filters.';
                row.append(emptyCell);
                tableBody.append(row);
            }

            for (const resource of filtered) {
                const row = document.createElement('tr');
                const resourceCell = document.createElement('td');
                const title = document.createElement('strong');
                const description = document.createElement('span');
                title.className = 'resource-title';
                title.textContent = resource.title || 'Untitled resource';
                description.className = 'resource-description';
                description.textContent = resource.description || 'No description';
                resourceCell.append(title, description);

                const ownerCell = document.createElement('td');
                ownerCell.textContent = resource.owner_name || 'PALs member';
                const typeCell = document.createElement('td');
                typeCell.textContent = resource.resource_type || 'link';
                const visibilityCell = document.createElement('td');
                visibilityCell.textContent = resource.visibility === 'community' ? 'public' : resource.visibility || 'private';
                const lifecycleCell = document.createElement('td');
                const lifecyclePill = document.createElement('span');
                lifecyclePill.className = 'telemetry-pill resource-status';
                lifecyclePill.dataset.status = resource.status || 'active';
                lifecyclePill.textContent = resource.status || 'active';
                lifecycleCell.append(lifecyclePill);
                const statusCell = document.createElement('td');
                const statusPill = document.createElement('span');
                statusPill.className = 'telemetry-pill resource-status';
                statusPill.dataset.status = resource.moderation_status || 'unknown';
                statusPill.textContent = resource.moderation_status || 'unknown';
                statusCell.append(statusPill);
                const submittedCell = document.createElement('td');
                const submittedDate = new Date(resource.created_at);
                submittedCell.textContent = Number.isNaN(submittedDate.getTime())
                    ? '—'
                    : submittedDate.toLocaleDateString();
                const sourceCell = document.createElement('td');
                if (resource.downloadable) {
                    const download = document.createElement('a');
                    download.href = developerRoute(`/dev/resources/${encodeURIComponent(resource.id)}/file`);
                    download.textContent = 'Download';
                    sourceCell.append(download);
                } else if (typeof resource.resource_url === 'string') {
                    try {
                        const resourceUrl = new URL(resource.resource_url);
                        if (resourceUrl.protocol === 'https:' || resourceUrl.protocol === 'http:') {
                            const link = document.createElement('a');
                            link.href = resourceUrl.href;
                            link.target = '_blank';
                            link.rel = 'noopener noreferrer';
                            link.textContent = 'Open';
                            sourceCell.append(link);
                        }
                    } catch {
                        sourceCell.textContent = '—';
                    }
                }

                const actionsCell = document.createElement('td');
                const actions = document.createElement('details');
                actions.className = 'resource-actions';
                actions.addEventListener('contextmenu', event => {
                    event.preventDefault();
                    actions.open = true;
                });
                const summary = document.createElement('summary');
                summary.textContent = 'Actions';
                const menu = document.createElement('div');
                menu.className = 'resource-action-menu';
                const actionButton = (label, callback) => {
                    const button = document.createElement('button');
                    button.type = 'button';
                    button.textContent = label;
                    button.addEventListener('click', () => {
                        actions.open = false;
                        callback();
                    });
                    return button;
                };
                menu.append(
                    actionButton(resource.status === 'archived' ? 'Restore' : 'Archive', async () => {
                        try {
                            await request(`/dev/resources/${encodeURIComponent(resource.id)}/status`, {
                                method: 'PATCH',
                                headers: { 'Content-Type': 'application/json' },
                                body: JSON.stringify({ status: resource.status === 'archived' ? 'active' : 'archived' }),
                            });
                            await loadResources();
                        } catch (error) {
                            errorMessage.textContent = `Unable to change resource status: ${error.message}`;
                            errorMessage.hidden = false;
                        }
                    }),
                    actionButton('Edit', () => openEditor(resource)),
                    actionButton('Delete', () => openDeleteDialog(resource))
                );
                if (resource.downloadable) {
                    const download = document.createElement('a');
                    download.href = developerRoute(`/dev/resources/${encodeURIComponent(resource.id)}/file`);
                    download.textContent = 'Download';
                    menu.append(download);
                }
                actions.append(summary, menu);
                actionsCell.append(actions);
                row.append(resourceCell, ownerCell, typeCell, visibilityCell, lifecycleCell, statusCell, submittedCell, sourceCell, actionsCell);
                row.addEventListener('contextmenu', event => {
                    if (event.target.closest('a,button,summary')) return;
                    event.preventDefault();
                    actions.open = true;
                });
                tableBody.append(row);
            }
            status.textContent = `Showing ${filtered.length} of ${resources.length} loaded resources (latest 100).`;
        };

        const loadResources = async () => {
            refresh.disabled = true;
            errorMessage.hidden = true;
            status.textContent = 'Loading resources…';
            try {
                const response = await fetch(developerRoute('/dev/resources'), { cache: 'no-store' });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                if (!Array.isArray(result?.items)) throw new Error('The resource response was invalid.');
                resources = result.items;
                updateCounts();
                renderResources();
            } catch (error) {
                resources = [];
                updateCounts();
                tableBody.replaceChildren();
                const row = document.createElement('tr');
                const errorCell = document.createElement('td');
                errorCell.colSpan = 9;
                errorCell.textContent = 'Resource data is unavailable.';
                row.append(errorCell);
                tableBody.append(row);
                status.textContent = 'Resource data could not be loaded.';
                errorMessage.textContent = `Unable to load resources: ${error.message}`;
                errorMessage.hidden = false;
                console.error('Unable to load developer resources:', error);
            } finally {
                refresh.disabled = false;
            }
        };

        search.addEventListener('input', renderResources);
        statusFilter.addEventListener('change', renderResources);
        refresh.addEventListener('click', loadResources);
        addButton.addEventListener('click', () => openEditor(null));
        page.querySelector('[data-resource-editor-close]').addEventListener('click', closeEditor);
        page.querySelector('[data-resource-editor-cancel]').addEventListener('click', closeEditor);
        page.querySelector('[data-resource-delete-cancel]').addEventListener('click', () => deleteDialog.close());
        editorForm.addEventListener('submit', async event => {
            event.preventDefault();
            const data = new FormData(editorForm);
            const resourceId = String(data.get('resourceId') || '');
            const title = String(data.get('title') || '').trim();
            const file = data.get('file');
            const resourceUrl = String(data.get('resourceUrl') || '').trim();
            const statusNode = editorForm.querySelector('[data-resource-editor-status]');
            const save = page.querySelector('[data-resource-editor-save]');
            if (!/^[\p{L}\p{N} #_-]+$/u.test(title)) {
                setFormStatus(statusNode, 'Use letters, numbers, spaces, #, dashes, or underscores in the resource name.', true);
                return;
            }
            if (!resourceId && !(file instanceof File && file.size > 0) && !resourceUrl) {
                setFormStatus(statusNode, 'Choose a file or provide a resource URL.', true);
                return;
            }
            if (file instanceof File && file.size > 50_000_000) {
                setFormStatus(statusNode, 'Files must be 50 MB or smaller.', true);
                return;
            }

            save.disabled = true;
            setFormStatus(statusNode, 'Saving resource…');
            const metadata = {
                title,
                description: String(data.get('description') || ''),
                resourceType: String(data.get('resourceType') || 'auto'),
                visibility: String(data.get('visibility') || 'private'),
                status: String(data.get('status') || 'active'),
            };
            try {
                if (!resourceId && file instanceof File && file.size > 0) {
                    const formData = new FormData();
                    formData.append('File', file);
                    Object.entries(metadata).forEach(([key, value]) => formData.append(key, value));
                    const response = await fetch(developerRoute('/dev/resources/upload'), { method: 'POST', body: formData, cache: 'no-store' });
                    const result = await response.json().catch(() => ({}));
                    if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                } else {
                    const body = { ...metadata };
                    if (resourceUrl) body.resourceUrl = resourceUrl;
                    await request(resourceId ? `/dev/resources/${encodeURIComponent(resourceId)}` : '/dev/resources', {
                        method: resourceId ? 'PATCH' : 'POST',
                        headers: { 'Content-Type': 'application/json' },
                        body: JSON.stringify(body),
                    });
                }
                editor.close();
                await loadResources();
            } catch (error) {
                setFormStatus(statusNode, `Unable to save resource: ${error.message}`, true);
            } finally {
                save.disabled = false;
            }
        });
        deleteForm.addEventListener('submit', async event => {
            event.preventDefault();
            if (!deleteTarget) return;
            const submit = deleteForm.querySelector('[type="submit"]');
            submit.disabled = true;
            const deleteStatus = deleteForm.querySelector('[data-resource-delete-status]');
            setFormStatus(deleteStatus, 'Deleting resource…');
            try {
                await request(`/dev/resources/${encodeURIComponent(deleteTarget.id)}`, {
                    method: 'DELETE',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ confirmationName: deleteForm.elements.confirmationName.value }),
                });
                deleteDialog.close();
                deleteTarget = null;
                await loadResources();
            } catch (error) {
                setFormStatus(deleteStatus, error.message, true);
            } finally {
                submit.disabled = false;
            }
        });
        await loadResources();
    }

    async function initializeDeveloperRequests() {
        const page = content.querySelector('[data-requests-page]');
        if (!page) return;
        const tableBody = page.querySelector('[data-request-rows]');
        const status = page.querySelector('[data-requests-status]');
        const errorMessage = page.querySelector('[data-requests-error]');
        const refresh = content.querySelector('[data-requests-refresh]');

        const loadRequests = async () => {
            refresh.disabled = true;
            errorMessage.hidden = true;
            status.textContent = 'Loading requests…';
            try {
                const response = await fetch(hostApiRoute('/requests'), { cache: 'no-store' });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                if (!Array.isArray(result?.items)) throw new Error('The request response was invalid.');
                tableBody.replaceChildren();

                for (const request of result.items) {
                    const row = document.createElement('tr');
                    const need = document.createElement('td');
                    const detail = document.createElement('span');
                    const level = document.createElement('small');
                    need.textContent = request.requested_help || 'No learning need specified';
                    detail.className = 'resource-description';
                    detail.textContent = `Current proficiency: ${request.current_proficiency ?? 'Not specified'}`;
                    level.append(detail);
                    need.append(level);

                    const student = document.createElement('td');
                    student.textContent = request.requester_name || request.requester_email || 'Student';
                    const subject = document.createElement('td');
                    subject.textContent = [request.subject, request.topic].filter(Boolean).join(' · ') || '—';
                    const format = document.createElement('td');
                    format.textContent = String(request.preferred_format || 'either').replaceAll('_', ' ');
                    const requestStatus = document.createElement('td');
                    requestStatus.textContent = request.request_status || 'unknown';
                    const submitted = document.createElement('td');
                    submitted.textContent = formatDateTime(request.created_at);
                    row.append(need, student, subject, format, requestStatus, submitted);
                    tableBody.append(row);
                }

                if (!result.items.length) {
                    const row = document.createElement('tr');
                    const cell = document.createElement('td');
                    cell.colSpan = 6;
                    cell.textContent = 'No learning requests have been submitted.';
                    row.append(cell);
                    tableBody.append(row);
                }
                status.textContent = `${result.items.length} learning request(s) loaded.`;
            } catch (error) {
                tableBody.replaceChildren();
                const row = document.createElement('tr');
                const cell = document.createElement('td');
                cell.colSpan = 6;
                cell.textContent = 'Learning request data is unavailable.';
                row.append(cell);
                tableBody.append(row);
                status.textContent = 'Learning requests could not be loaded.';
                errorMessage.textContent = `Unable to load requests: ${error.message}`;
                errorMessage.hidden = false;
                console.error('Unable to load developer requests:', error);
            } finally {
                refresh.disabled = false;
            }
        };

        refresh.addEventListener('click', loadRequests);
        await loadRequests();
    }

    async function initializeDeveloperReports() {
        const page = content.querySelector('[data-reports-page]');
        if (!page) return;
        const tableBody = page.querySelector('[data-report-rows]');
        const status = page.querySelector('[data-reports-status]');
        const errorMessage = page.querySelector('[data-reports-error]');
        const refresh = content.querySelector('[data-reports-refresh]');
        const filter = page.querySelector('[data-report-filter]');
        const detailsDialog = content.querySelector('[data-report-details-dialog]');
        const profileDialog = content.querySelector('[data-report-profile-dialog]');
        let reports = [];

        const request = async (path, options = {}) => {
            const response = await fetch(hostApiRoute(path), {
                credentials: 'same-origin',
                cache: 'no-store',
                ...options,
                headers: { 'Content-Type': 'application/json', ...(options.headers || {}) }
            });
            const body = await response.json().catch(() => ({}));
            if (!response.ok) throw new Error(body?.error?.message || `HTTP ${response.status}`);
            return body;
        };

        const makeButton = (label, className, handler) => {
            const button = document.createElement('button');
            button.type = 'button';
            button.className = className;
            button.textContent = label;
            button.addEventListener('click', handler);
            return button;
        };

        const render = () => {
            const term = filter.value.trim().toLocaleLowerCase();
            const visible = reports.filter(report => [
                report.reported_user_name,
                report.reported_user_email,
                report.reporter_name,
                report.reporter_email,
                report.offense_code,
                report.details,
                report.status
            ].some(value => String(value ?? '').toLocaleLowerCase().includes(term)));
            tableBody.replaceChildren();

            for (const report of visible) {
                const row = document.createElement('tr');
                const target = document.createElement('td');
                target.textContent = `${report.reported_user_name || 'PALs user'} (#${report.reported_user_id})`;
                const reporter = document.createElement('td');
                reporter.textContent = report.reporter_name || report.reporter_email || `User #${report.reporter_user_id}`;
                const offense = document.createElement('td');
                offense.textContent = String(report.offense_code || 'other').replaceAll('_', ' ');
                const details = document.createElement('td');
                details.textContent = report.details || 'No additional details';
                const submitted = document.createElement('td');
                submitted.textContent = formatDateTime(report.created_at);
                const reportStatus = document.createElement('td');
                reportStatus.textContent = report.status || 'open';
                const actions = document.createElement('td');
                actions.className = 'report-actions';

                actions.append(makeButton('Check', 'btn-ghost', async () => {
                    try {
                        await request(`/reports/${encodeURIComponent(report.id)}/check`, { method: 'POST' });
                        detailsDialog.querySelector('[data-report-details-user]').textContent =
                            `${report.reported_user_name || 'PALs user'} (#${report.reported_user_id})`;
                        detailsDialog.querySelector('[data-report-details-reason]').textContent =
                            String(report.offense_code || 'other').replaceAll('_', ' ');
                        detailsDialog.querySelector('[data-report-details-text]').textContent =
                            report.details || 'No additional details were provided.';
                        detailsDialog.querySelector('[data-report-details-context]').textContent =
                            report.message_id
                                ? `Conversation #${report.conversation_id}; message reference #${report.message_id}. Message text is not included in this report view.`
                                : report.conversation_id
                                    ? `Conversation #${report.conversation_id}.`
                                    : 'Submitted from a user profile.';
                        detailsDialog.querySelector('[data-report-details-meta]').textContent =
                            `Submitted by ${report.reporter_name || report.reporter_email || `user #${report.reporter_user_id}`} · ${formatDateTime(report.created_at)}`;
                        detailsDialog.querySelector('[data-report-details-status]').textContent = 'Marked as reviewed.';
                        detailsDialog.showModal();
                        await loadReports();
                    } catch (error) {
                        showError(`Unable to review this report: ${error.message}`);
                    }
                }));
                actions.append(makeButton('Profile', 'btn-ghost', () => void showProfile(report.reported_user_id)));

                const muted = report.muted_until && new Date(report.muted_until).getTime() > Date.now();
                actions.append(makeButton(muted ? 'Unmute' : 'Mute', 'btn-ghost', async () => {
                    const action = muted ? 'unmute' : 'mute';
                    if (!window.confirm(`${muted ? 'Remove the chat mute from' : 'Mute'} ${report.reported_user_name || 'this user'}${muted ? '?' : ' for 24 hours?'}`)) return;
                    try {
                        const path = `/users/${encodeURIComponent(report.reported_user_id)}/chat-mute`;
                        await request(muted ? `${path}?reportId=${encodeURIComponent(report.id)}` : path, {
                            method: muted ? 'DELETE' : 'POST',
                            ...(muted ? {} : { body: JSON.stringify({ reportId: Number(report.id) }) })
                        });
                        status.textContent = `${report.reported_user_name || 'User'} was ${action === 'mute' ? 'muted for 24 hours' : 'unmuted'}.`;
                        await loadReports();
                    } catch (error) {
                        showError(`Unable to ${action} user: ${error.message}`);
                    }
                }));

                const suspended = report.account_status === 'suspended';
                actions.append(makeButton(suspended ? 'Reinstate' : 'Suspend', 'btn-ghost', async () => {
                    const nextStatus = suspended ? 'active' : 'suspended';
                    if (!window.confirm(`${suspended ? 'Reinstate' : 'Suspend'} ${report.reported_user_name || 'this user'}${suspended ? '?' : '? They will be unable to sign in.'}`)) return;
                    try {
                        await request(`/users/${encodeURIComponent(report.reported_user_id)}/status`, {
                            method: 'PATCH',
                            body: JSON.stringify({ accountStatus: nextStatus })
                        });
                        status.textContent = `${report.reported_user_name || 'User'} was ${nextStatus === 'suspended' ? 'suspended' : 'reinstated'}.`;
                        await loadReports();
                    } catch (error) {
                        showError(`Unable to ${nextStatus === 'suspended' ? 'suspend' : 'reinstate'} user: ${error.message}`);
                    }
                }));

                row.append(target, reporter, offense, details, submitted, reportStatus, actions);
                tableBody.append(row);
            }

            if (visible.length === 0) {
                const row = document.createElement('tr');
                const cell = document.createElement('td');
                cell.colSpan = 7;
                cell.textContent = reports.length ? 'No reports match this filter.' : 'No user reports have been submitted.';
                row.append(cell);
                tableBody.append(row);
            }
            status.textContent = `Showing ${visible.length} of ${reports.length} reports.`;
        };

        const showError = message => {
            errorMessage.textContent = message;
            errorMessage.hidden = false;
        };

        const loadReports = async () => {
            refresh.disabled = true;
            errorMessage.hidden = true;
            status.textContent = 'Loading reports…';
            try {
                const result = await request('/reports');
                if (!Array.isArray(result?.items)) throw new Error('The reports response was invalid.');
                reports = result.items;
                render();
            } catch (error) {
                reports = [];
                tableBody.replaceChildren();
                const row = document.createElement('tr');
                const cell = document.createElement('td');
                cell.colSpan = 7;
                cell.textContent = 'Reports could not be loaded.';
                row.append(cell);
                tableBody.append(row);
                status.textContent = 'Report data is unavailable.';
                showError(`Unable to load reports: ${error.message}`);
                console.error('Unable to load developer reports:', error);
            } finally {
                refresh.disabled = false;
            }
        };

        const showProfile = async userId => {
            const fields = {
                meta: '[data-report-profile-meta]',
                status: '[data-report-profile-status]',
                grade: '[data-report-profile-grade]',
                strand: '[data-report-profile-strand]',
                bio: '[data-report-profile-bio]',
                subjects: '[data-report-profile-subjects]'
            };
            const nodes = Object.fromEntries(Object.entries(fields).map(([key, selector]) => [key, profileDialog.querySelector(selector)]));
            nodes.meta.textContent = 'Loading profile…';
            profileDialog.showModal();
            try {
                const result = await request(`/users/${encodeURIComponent(userId)}/profile`);
                const profile = result.profile;
                nodes.meta.textContent = `${profile.display_name || 'PALs user'} · ${profile.email || ''}`;
                nodes.status.textContent = profile.account_status || 'unknown';
                nodes.grade.textContent = [profile.grade_level ? `Grade ${profile.grade_level}` : '', profile.section || ''].filter(Boolean).join(' · ') || 'Not provided';
                nodes.strand.textContent = profile.strand || 'Not provided';
                nodes.bio.textContent = profile.bio || 'No bio provided';
                nodes.subjects.textContent = profile.subjects || 'No subject preferences';
            } catch (error) {
                nodes.meta.textContent = `Profile could not be loaded: ${error.message}`;
            }
        };

        refresh.addEventListener('click', loadReports);
        filter.addEventListener('input', render);
        content.querySelectorAll('[data-report-dialog-close], [data-report-profile-close]').forEach(button => {
            button.addEventListener('click', () => button.closest('dialog').close());
        });
        await loadReports();
    }

    async function initializeDeveloperChat() {
        const page = content.querySelector('[data-developer-chat]');
        if (!page) return;
        const tabs = [...page.querySelectorAll('[data-chat-tab]')];
        const refresh = content.querySelector('[data-chat-refresh]');
        const error = page.querySelector('[data-chat-error]');
        const form = page.querySelector('[data-announcement-form]');
        const formStatus = page.querySelector('[data-announcement-status]');
        const submit = page.querySelector('[data-announcement-submit]');
        const maintenanceForm = page.querySelector('[data-maintenance-form]');
        const maintenanceStatus = page.querySelector('[data-maintenance-status]');
        const maintenanceSubmit = page.querySelector('[data-maintenance-submit]');
        const maintenanceCalendar = page.querySelector('[data-maintenance-calendar]');
        const maintenanceTime = page.querySelector('[data-maintenance-time]');
        const maintenanceExpiryDate = page.querySelector('[data-maintenance-expiry-date]');
        const maintenanceExpiryTime = page.querySelector('[data-maintenance-expiry-time]');
        const maintenanceNoticeList = page.querySelector('[data-maintenance-notice-list]');
        const maintenanceLifecycle = page.querySelector('[data-maintenance-lifecycle]');
        const maintenanceCurrentState = page.querySelector('[data-maintenance-current-state]');
        const workspaceButtons = [...page.querySelectorAll('[data-support-workspace-view]')];
        const ticketList = page.querySelector('[data-admin-support-ticket-list]');
        const ticketCount = page.querySelector('[data-support-ticket-count]');
        const announcementsView = page.querySelector('[data-announcements-view]');
        const inboxView = page.querySelector('[data-support-inbox]');
        const emptyTicket = page.querySelector('[data-admin-ticket-empty]');
        const ticketThread = page.querySelector('[data-admin-ticket-thread]');
        const ticketSubject = page.querySelector('[data-admin-ticket-subject]');
        const ticketMeta = page.querySelector('[data-admin-ticket-meta]');
        const ticketStatus = page.querySelector('[data-admin-ticket-status]');
        const ticketMessages = page.querySelector('[data-admin-ticket-messages]');
        const replyForm = page.querySelector('[data-admin-ticket-reply]');
        const replyStatus = page.querySelector('[data-admin-ticket-reply-status]');
        const replyButton = page.querySelector('[data-admin-ticket-send]');
        const endpoints = {
            logs: '/chat/moderation/logs',
            archives: '/chat/moderation/archives',
            calls: '/chat/moderation/calls',
            violations: '/chat/moderation/violations',
            announcements: '/chat/announcements',
            maintenance: '/chat/maintenance',
        };
        const columns = { logs: 6, archives: 6, calls: 7, violations: 6 };
        let activeTab = 'logs';
        let activeWorkspaceView = 'announcements';
        let selectedTicketId = null;
        let loadingTickets = false;
        let ticketThreadRequest = 0;
        let maintenanceNotices = [];
        let loadingMaintenanceNotices = false;
        let selectedMaintenanceDate = '';
        const todayParts = phtCalendarDateKey(new Date()).split('-').map(Number);
        let displayedMaintenanceMonth = new Date(Date.UTC(todayParts[0], todayParts[1] - 1, 1));
        const maintenanceMonthLabel = maintenanceCalendar.querySelector('[data-maintenance-calendar-month]');
        const maintenanceDaysGrid = maintenanceCalendar.querySelector('[data-maintenance-calendar-days]');
        const maintenanceSelectionLabel = maintenanceCalendar.querySelector('[data-maintenance-calendar-selection]');

        function phtCalendarDateKey(date) {
            const parts = new Intl.DateTimeFormat('en-CA', {
                timeZone: 'Asia/Manila',
                year: 'numeric',
                month: '2-digit',
                day: '2-digit',
            }).formatToParts(date);
            const values = Object.fromEntries(parts.map(part => [part.type, part.value]));
            return `${values.year}-${values.month}-${values.day}`;
        }

        function maintenanceDateFromKey(value) {
            const [year, month, day] = value.split('-').map(Number);
            return new Date(Date.UTC(year, month - 1, day));
        }

        function formatPhtCalendarDate(date, options) {
            return new Intl.DateTimeFormat(undefined, {
                timeZone: 'Asia/Manila',
                ...options,
            }).format(date);
        }

        function formatPhtMaintenanceTimestamp(value) {
            const date = new Date(value);
            if (Number.isNaN(date.getTime())) throw new Error('A maintenance notice has an invalid timestamp.');
            return new Intl.DateTimeFormat(undefined, {
                timeZone: 'Asia/Manila',
                dateStyle: 'medium',
                timeStyle: 'short',
            }).format(date) + ' PHT';
        }

        function maintenanceNoticePhase(item, now = Date.now()) {
            const maintenanceAt = Date.parse(item.maintenance_at_utc);
            const expiresAt = Date.parse(item.expires_at_utc);
            if (!Number.isFinite(maintenanceAt) || !Number.isFinite(expiresAt)) {
                throw new Error('A maintenance notice has an invalid schedule.');
            }
            if (now < maintenanceAt) return 'pre_maintenance';
            if (now < expiresAt) return 'maintenance';
            return 'post_maintenance';
        }

        function renderMaintenanceLifecycle(items) {
            const phasedItems = items.map(item => ({ item, phase: maintenanceNoticePhase(item) }));
            const current = phasedItems.find(entry => entry.phase === 'maintenance')
                || phasedItems
                    .filter(entry => entry.phase === 'pre_maintenance')
                    .sort((first, second) =>
                        Date.parse(first.item.maintenance_at_utc) - Date.parse(second.item.maintenance_at_utc))[0]
                || phasedItems
                    .filter(entry => entry.phase === 'post_maintenance')
                    .sort((first, second) =>
                        Date.parse(second.item.expires_at_utc) - Date.parse(first.item.expires_at_utc))[0];

            maintenanceLifecycle.querySelectorAll('[data-maintenance-phase]').forEach(stage => {
                stage.classList.toggle('is-current', stage.dataset.maintenancePhase === current?.phase);
            });
            if (!current) {
                maintenanceCurrentState.textContent = 'No maintenance schedule has been published.';
                return;
            }

            const descriptions = {
                pre_maintenance: 'Pre-maintenance: learners receive the popup and chat remains available.',
                maintenance: 'Maintenance: chat is unavailable until the scheduled end time.',
                post_maintenance: 'Post-maintenance: maintenance has finished and the completion status is shown.'
            };
            maintenanceCurrentState.textContent = descriptions[current.phase];
        }

        function renderMaintenanceCalendar() {
            const year = displayedMaintenanceMonth.getUTCFullYear();
            const month = displayedMaintenanceMonth.getUTCMonth();
            const monthDate = new Date(Date.UTC(year, month, 1));
            const todayKey = phtCalendarDateKey(new Date());
            maintenanceMonthLabel.textContent = formatPhtCalendarDate(monthDate, { month: 'long', year: 'numeric' });
            maintenanceDaysGrid.replaceChildren();

            const firstDayIndex = (new Date(Date.UTC(year, month, 1)).getUTCDay() + 6) % 7;
            const totalDays = new Date(Date.UTC(year, month + 1, 0)).getUTCDate();
            const rows = Math.ceil((firstDayIndex + totalDays) / 7);
            maintenanceDaysGrid.style.gridTemplateRows = `repeat(${rows}, minmax(56px, 1fr))`;
            for (let index = 0; index < firstDayIndex; index++) {
                const empty = document.createElement('span');
                empty.className = 'session-calendar-empty';
                empty.setAttribute('aria-hidden', 'true');
                maintenanceDaysGrid.append(empty);
            }

            const noticeCounts = new Map();
            for (const notice of maintenanceNotices) {
                const date = new Date(notice.maintenance_at_utc);
                if (Number.isNaN(date.getTime())) throw new Error('A maintenance notice has an invalid timestamp.');
                const dateKey = phtCalendarDateKey(date);
                noticeCounts.set(dateKey, (noticeCounts.get(dateKey) || 0) + 1);
            }

            for (let day = 1; day <= totalDays; day++) {
                const dateKey = `${year}-${String(month + 1).padStart(2, '0')}-${String(day).padStart(2, '0')}`;
                const date = maintenanceDateFromKey(dateKey);
                const count = noticeCounts.get(dateKey) || 0;
                const button = document.createElement('button');
                button.className = 'session-calendar-day';
                button.type = 'button';
                button.dataset.calendarDate = dateKey;
                button.setAttribute('aria-pressed', String(selectedMaintenanceDate === dateKey));
                button.setAttribute('aria-label',
                    `${formatPhtCalendarDate(date, { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })}, ` +
                    `${count} ${count === 1 ? 'maintenance notice' : 'maintenance notices'}`);
                button.disabled = dateKey < todayKey;
                if (dateKey === todayKey) button.classList.add('is-today');
                if (selectedMaintenanceDate === dateKey) button.classList.add('is-selected');
                if (count > 0) button.classList.add('has-sessions');

                const number = document.createElement('span');
                number.className = 'session-calendar-day-number';
                number.textContent = String(day);
                button.append(number);
                if (count > 0) {
                    const eventCount = document.createElement('span');
                    eventCount.className = 'session-calendar-event-count';
                    eventCount.textContent = `${count} ${count === 1 ? 'notice' : 'notices'}`;
                    button.append(eventCount);
                }

                button.addEventListener('click', () => selectMaintenanceDate(dateKey, true));
                maintenanceDaysGrid.append(button);
            }

            const filledCells = firstDayIndex + totalDays;
            for (let index = filledCells; index < rows * 7; index++) {
                const empty = document.createElement('span');
                empty.className = 'session-calendar-empty';
                empty.setAttribute('aria-hidden', 'true');
                maintenanceDaysGrid.append(empty);
            }
        }

        function selectMaintenanceDate(dateKey, moveFocus = false) {
            selectedMaintenanceDate = dateKey;
            maintenanceCalendar.dataset.selectedDate = dateKey;
            if (!maintenanceExpiryDate.value) maintenanceExpiryDate.value = dateKey;
            if (!maintenanceExpiryTime.value && maintenanceTime.value) maintenanceExpiryTime.value = maintenanceTime.value;
            const date = maintenanceDateFromKey(dateKey);
            maintenanceSelectionLabel.textContent =
                `Expected maintenance ${formatPhtCalendarDate(date, { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })}` +
                `${maintenanceTime.value ? ` at ${maintenanceTime.value}` : ''} PHT.`;
            renderMaintenanceCalendar();
            if (moveFocus)
                maintenanceDaysGrid.querySelector(`[data-calendar-date="${dateKey}"]`)?.focus();
        }

        maintenanceCalendar.querySelector('[data-maintenance-calendar-prev]').addEventListener('click', () => {
            displayedMaintenanceMonth = new Date(Date.UTC(
                displayedMaintenanceMonth.getUTCFullYear(),
                displayedMaintenanceMonth.getUTCMonth() - 1,
                1));
            renderMaintenanceCalendar();
        });
        maintenanceCalendar.querySelector('[data-maintenance-calendar-next]').addEventListener('click', () => {
            displayedMaintenanceMonth = new Date(Date.UTC(
                displayedMaintenanceMonth.getUTCFullYear(),
                displayedMaintenanceMonth.getUTCMonth() + 1,
                1));
            renderMaintenanceCalendar();
        });
        maintenanceCalendar.querySelector('[data-maintenance-calendar-today]').addEventListener('click', () => {
            const todayKey = phtCalendarDateKey(new Date());
            const todayParts = todayKey.split('-').map(Number);
            displayedMaintenanceMonth = new Date(Date.UTC(todayParts[0], todayParts[1] - 1, 1));
            selectMaintenanceDate(todayKey, true);
        });
        maintenanceTime.addEventListener('change', () => {
            if (selectedMaintenanceDate) selectMaintenanceDate(selectedMaintenanceDate);
        });
        maintenanceExpiryDate.addEventListener('change', () => {
            maintenanceExpiryDate.setCustomValidity('');
        });
        maintenanceExpiryTime.addEventListener('change', () => {
            maintenanceExpiryTime.setCustomValidity('');
        });
        renderMaintenanceCalendar();

        const makeRow = values => {
            const row = document.createElement('tr');
            values.forEach(value => {
                const cell = document.createElement('td');
                if (value instanceof Node) cell.append(value);
                else cell.textContent = String(value ?? '—');
                row.append(cell);
            });
            return row;
        };

        const renderTab = (name, items) => {
            const tableBody = page.querySelector(`[data-chat-rows="${name}"]`);
            tableBody.replaceChildren();
            if (name === 'announcements') {
                if (!items.length) {
                    const empty = document.createElement('p');
                    empty.className = 'support-chat-empty';
                    empty.textContent = 'No announcements yet. Post an update for learners below.';
                    tableBody.append(empty);
                    return;
                }
                tableBody.replaceChildren(...items.map(item => {
                    const article = document.createElement('article');
                    article.className = `announcement-message${item.status === 'archived' ? ' is-archived' : ''}`;
                    const header = document.createElement('div');
                    header.className = 'announcement-message-header';
                    const author = document.createElement('div');
                    author.className = 'announcement-message-author';
                    const avatar = document.createElement('span');
                    avatar.className = 'announcement-message-avatar';
                    avatar.textContent = String(item.author_name || 'P').trim().slice(0, 1).toUpperCase();
                    const authorDetails = document.createElement('div');
                    const name = document.createElement('strong');
                    name.textContent = item.author_name || 'PALs staff';
                    const meta = document.createElement('span');
                    meta.textContent = `${String(item.audience_role || 'all_learners').replaceAll('_', ' ')} · ${formatDateTime(item.published_at)}`;
                    authorDetails.append(name, meta);
                    author.append(avatar, authorDetails);
                    const state = document.createElement('span');
                    state.className = 'announcement-message-state';
                    state.textContent = item.status || 'published';
                    header.append(author, state);
                    const title = document.createElement('h4');
                    title.textContent = item.title || 'PALs announcement';
                    const message = document.createElement('div');
                    message.className = 'chat-markdown announcement-message-body';
                    PalsMarkdown.append(message, item.message_body || '');
                    article.append(header, title, message);
                    return article;
                }));
                return;
            }
            const rows = items.map(item => {
                if (name === 'logs') {
                    return makeRow([
                        item.message_id,
                        item.conversation_id,
                        item.sender_name,
                        item.sender_role,
                        item.moderation_status,
                        formatDateTime(item.sent_at),
                    ]);
                }
                if (name === 'archives') {
                    return makeRow([
                        item.archived_by_name || item.archived_by_user_id,
                        `${item.subject || 'Conversation'} · ${item.conversation_id}`,
                        item.sender_name || item.sender_user_id,
                        item.message_body,
                        formatDateTime(item.sent_at),
                        formatDateTime(item.archived_at),
                    ]);
                }
                if (name === 'calls') {
                    const limited = document.createElement('span');
                    limited.className = 'telemetry-pill';
                    limited.dataset.status = item.rate_limited ? 'error' : 'alive';
                    limited.textContent = item.rate_limited ? 'Yes' : 'No';
                    return makeRow([
                        formatDateTime(item.created_at),
                        item.account_name || item.account_user_id || 'Unknown',
                        item.http_method,
                        item.route,
                        item.response_status,
                        limited,
                        `${item.duration_ms ?? 0} ms`,
                    ]);
                }
                if (name === 'violations') {
                    return makeRow([
                        item.user_name || item.user_id,
                        item.user_role,
                        item.conversation_id,
                        item.peer_name || item.peer_user_id,
                        item.trigger_code,
                        formatDateTime(item.created_at),
                    ]);
                }
                return makeRow([]);
            });
            if (rows.length) {
                tableBody.replaceChildren(...rows);
            } else {
                const row = document.createElement('tr');
                const cell = document.createElement('td');
                cell.colSpan = columns[name];
                cell.textContent = `No ${name === 'calls' ? 'chat API calls' : name} found.`;
                row.append(cell);
                tableBody.append(row);
            }
        };

        const renderMaintenanceNotices = items => {
            maintenanceNoticeList.replaceChildren();
            renderMaintenanceLifecycle(items);
            if (!items.length) {
                const empty = document.createElement('p');
                empty.className = 'support-chat-empty';
                empty.textContent = 'No maintenance notices yet.';
                maintenanceNoticeList.append(empty);
                return;
            }

            maintenanceNoticeList.replaceChildren(...items.map(item => {
                const article = document.createElement('article');
                article.className = 'maintenance-notice-history-item';
                const header = document.createElement('header');
                const author = document.createElement('strong');
                author.textContent = `Developer: ${item.author_name || 'PALs staff'}`;
                const state = document.createElement('span');
                const phase = maintenanceNoticePhase(item);
                state.dataset.noticeStatus = phase;
                state.textContent = {
                    pre_maintenance: 'Pre-maintenance',
                    maintenance: 'Maintenance',
                    post_maintenance: 'Post-maintenance'
                }[phase];
                header.append(author, state);
                const message = document.createElement('p');
                message.textContent = item.message_body || '';
                const maintenance = document.createElement('small');
                maintenance.textContent = `Maintenance: ${formatPhtMaintenanceTimestamp(item.maintenance_at_utc)}`;
                const expiry = document.createElement('small');
                expiry.textContent = `Notice expiry: ${formatPhtMaintenanceTimestamp(item.expires_at_utc)}`;
                article.append(header, message, maintenance, expiry);
                return article;
            }));
        };

        const loadMaintenanceNotices = async () => {
            if (loadingMaintenanceNotices) return;
            loadingMaintenanceNotices = true;
            try {
                const response = await fetch(hostApiRoute(endpoints.maintenance), { cache: 'no-store' });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                if (!Array.isArray(result?.items)) throw new Error('The maintenance notice response was invalid.');
                maintenanceNotices = result.items;
                renderMaintenanceNotices(maintenanceNotices);
                renderMaintenanceCalendar();
            } catch (loadError) {
                const message = document.createElement('p');
                message.className = 'support-chat-empty form-status-error';
                message.textContent = `Maintenance notices are unavailable: ${loadError.message}`;
                maintenanceNoticeList.replaceChildren(message);
                setFormStatus(maintenanceStatus, `Unable to load maintenance notices: ${loadError.message}`, true);
                console.error('Unable to load developer maintenance notices:', loadError);
            } finally {
                loadingMaintenanceNotices = false;
            }
        };

        const loadTab = async (name = activeTab) => {
            if (name === 'maintenance') return;
            const target = page.querySelector(`[data-chat-rows="${name}"]`);
            target.replaceChildren();
            if (name === 'announcements') {
                const loading = document.createElement('p');
                loading.className = 'support-chat-empty';
                loading.textContent = 'Loading announcements…';
                target.append(loading);
            } else {
                const loadingRow = document.createElement('tr');
                const loadingCell = document.createElement('td');
                loadingCell.colSpan = columns[name];
                loadingCell.textContent = 'Loading…';
                loadingRow.append(loadingCell);
                target.append(loadingRow);
            }
            error.hidden = true;
            try {
                const response = await fetch(hostApiRoute(endpoints[name]), { cache: 'no-store' });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                if (!Array.isArray(result?.items)) throw new Error('The chat moderation response was invalid.');
                renderTab(name, result.items);
            } catch (loadError) {
                if (name === 'announcements') {
                    const message = document.createElement('p');
                    message.className = 'support-chat-empty form-status-error';
                    message.textContent = 'System announcements are unavailable.';
                    target.replaceChildren(message);
                } else {
                    const row = document.createElement('tr');
                    const cell = document.createElement('td');
                    cell.colSpan = columns[name];
                    cell.textContent = 'This chat moderation view is unavailable.';
                    row.append(cell);
                    target.replaceChildren(row);
                }
                error.textContent = `Unable to load ${name}: ${loadError.message}`;
                error.hidden = false;
                console.error(`Unable to load developer chat ${name}:`, loadError);
            }
        };

        const formatMessageTime = value => {
            const date = new Date(value);
            return Number.isNaN(date.getTime()) ? 'Just now' : date.toLocaleString();
        };
        const renderTicketMessages = items => {
            const wasAtBottom = ticketMessages.childElementCount === 0
                || ticketMessages.scrollHeight - ticketMessages.scrollTop - ticketMessages.clientHeight < 56;
            ticketMessages.replaceChildren(...items.map(item => {
                const article = document.createElement('article');
                article.className = `support-chat-message${item.isSupportStaff ? ' is-staff' : ' is-requester'}`;
                const header = document.createElement('div');
                header.className = 'support-chat-message-heading';
                const name = document.createElement('strong');
                name.textContent = item.senderName || 'PALs member';
                const role = document.createElement('span');
                role.textContent = item.senderRole === 'tutor'
                    ? 'Teacher'
                    : item.senderRole === 'admin' || item.senderRole === 'developer'
                        ? 'Administrator'
                        : 'Student';
                const time = document.createElement('time');
                time.textContent = formatMessageTime(item.sentAt);
                header.append(name, role, time);
                const body = document.createElement('div');
                body.className = 'chat-markdown';
                PalsMarkdown.append(body, item.messageBody || '');
                article.append(header, body);
                return article;
            }));
            if (wasAtBottom) ticketMessages.scrollTop = ticketMessages.scrollHeight;
        };

        const loadTicketThread = async ticketId => {
            const requestedTicketId = Number(ticketId);
            selectedTicketId = requestedTicketId;
            const requestId = ++ticketThreadRequest;
            try {
                const response = await fetch(hostApiRoute(`/support/tickets/${requestedTicketId}`), { cache: 'no-store' });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                if (requestId !== ticketThreadRequest || requestedTicketId !== selectedTicketId) return;
                if (!result.ticket || !Array.isArray(result.messages))
                    throw new Error('The support conversation response was invalid.');
                const ticket = result.ticket;
                ticketSubject.textContent = ticket.subject || 'Student support request';
                ticketMeta.textContent = `${ticket.requesterName || 'Student'} · Assigned to ${ticket.assignedStaffName || 'PALs support'}`;
                ticketStatus.textContent = String(ticket.ticketStatus || 'open').replaceAll('_', ' ');
                ticketStatus.dataset.status = ticket.ticketStatus || 'open';
                renderTicketMessages(result.messages);
                const isClosed = ticket.ticketStatus === 'resolved' || ticket.ticketStatus === 'closed';
                replyForm.elements.message.disabled = isClosed;
                replyButton.disabled = isClosed;
                if (isClosed) setFormStatus(replyStatus, 'This ticket is closed.');
                else setFormStatus(replyStatus, '');
                emptyTicket.hidden = true;
                ticketThread.hidden = false;
                error.hidden = true;
            } catch (loadError) {
                if (requestId !== ticketThreadRequest || requestedTicketId !== selectedTicketId) return;
                selectedTicketId = null;
                ticketThread.hidden = true;
                emptyTicket.hidden = false;
                const message = document.createElement('p');
                message.className = 'support-chat-empty form-status-error';
                message.textContent = `The student conversation could not be loaded: ${loadError.message}`;
                ticketMessages.replaceChildren(message);
                error.textContent = `Unable to load support ticket: ${loadError.message}`;
                error.hidden = false;
                console.error('Unable to load developer support ticket:', loadError);
            }
        };

        const loadSupportTickets = async () => {
            if (loadingTickets) return;
            loadingTickets = true;
            try {
                const response = await fetch(hostApiRoute('/support/tickets'), { cache: 'no-store' });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                if (!Array.isArray(result?.items)) throw new Error('The support ticket list response was invalid.');
                const items = result.items;
                ticketCount.textContent = String(items.filter(item => !['resolved', 'closed'].includes(item.ticketStatus)).length);
                if (!items.length) {
                    const empty = document.createElement('p');
                    empty.className = 'support-chat-empty';
                    empty.textContent = 'No student tickets yet.';
                    ticketList.replaceChildren(empty);
                    selectedTicketId = null;
                    ticketThreadRequest++;
                    ticketThread.hidden = true;
                    emptyTicket.hidden = false;
                    return;
                }
                const selected = items.find(item => item.id === selectedTicketId) || items[0];
                ticketList.replaceChildren(...items.map(item => {
                    const button = document.createElement('button');
                    button.type = 'button';
                    button.className = 'support-ticket-list-item';
                    button.setAttribute('aria-current', String(item.id === selected.id));
                    const title = document.createElement('strong');
                    title.textContent = item.requesterName || 'Student';
                    const preview = document.createElement('span');
                    preview.textContent = item.lastMessage || item.subject || 'No messages yet.';
                    const detail = document.createElement('small');
                    detail.textContent = `${String(item.ticketStatus || 'open').replaceAll('_', ' ')} · ${formatMessageTime(item.updatedAt)}`;
                    button.append(title, preview, detail);
                    button.addEventListener('click', () => void loadTicketThread(item.id));
                    return button;
                }));
                if (selectedTicketId === null || activeWorkspaceView === 'tickets')
                    await loadTicketThread(selected.id);
            } catch (loadError) {
                const message = document.createElement('p');
                message.className = 'support-chat-empty form-status-error';
                message.textContent = `Student tickets are unavailable: ${loadError.message}`;
                ticketList.replaceChildren(message);
                error.textContent = `Unable to load support tickets: ${loadError.message}`;
                error.hidden = false;
                console.error('Unable to load developer support tickets:', loadError);
            } finally {
                loadingTickets = false;
            }
        };

        const selectWorkspaceView = view => {
            activeWorkspaceView = view;
            workspaceButtons.forEach(button => button.setAttribute('aria-pressed', String(button.dataset.supportWorkspaceView === view)));
            announcementsView.hidden = view !== 'announcements';
            inboxView.hidden = view !== 'tickets';
            ticketList.hidden = view !== 'tickets';
            if (view === 'announcements') {
                void loadTab('announcements');
                void loadMaintenanceNotices();
            }
            else void loadSupportTickets();
        };

        const selectTab = name => {
            activeTab = name;
            tabs.forEach(tab => {
                const selected = tab.dataset.chatTab === name;
                tab.setAttribute('aria-selected', String(selected));
                tab.tabIndex = selected ? 0 : -1;
            });
            page.querySelectorAll('[data-chat-panel]').forEach(panel => {
                panel.hidden = panel.dataset.chatPanel !== name;
            });
            if (name !== 'maintenance') void loadTab(name);
            if (name === 'maintenance') void loadMaintenanceNotices();
            if (name === 'announcements' && activeWorkspaceView === 'tickets') void loadSupportTickets();
        };

        tabs.forEach((tab, index) => {
            tab.addEventListener('click', () => selectTab(tab.dataset.chatTab));
            tab.addEventListener('keydown', event => {
                if (event.key !== 'ArrowRight' && event.key !== 'ArrowLeft') return;
                event.preventDefault();
                const offset = event.key === 'ArrowRight' ? 1 : -1;
                const next = tabs[(index + offset + tabs.length) % tabs.length];
                selectTab(next.dataset.chatTab);
                next.focus();
            });
        });
        workspaceButtons.forEach(button => {
            button.addEventListener('click', () => selectWorkspaceView(button.dataset.supportWorkspaceView));
        });
        refresh.addEventListener('click', () => {
            if (activeTab === 'announcements' && activeWorkspaceView === 'tickets') {
                void loadSupportTickets();
            } else {
                if (activeTab === 'maintenance') void loadMaintenanceNotices();
                else void loadTab();
            }
        });
        form.addEventListener('submit', async event => {
            event.preventDefault();
            submit.disabled = true;
            setFormStatus(formStatus, 'Publishing…');
            error.hidden = true;
            try {
                const body = Object.fromEntries(new FormData(form).entries());
                const response = await fetch(hostApiRoute('/chat/announcements'), {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify(body),
                });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                form.reset();
                setFormStatus(formStatus, 'Announcement published.');
                await loadTab('announcements');
            } catch (publishError) {
                setFormStatus(formStatus, `Unable to publish: ${publishError.message}`, true);
                console.error('Unable to publish system announcement:', publishError);
            } finally {
                submit.disabled = false;
            }
        });
        maintenanceForm.addEventListener('submit', async event => {
            event.preventDefault();
            const message = maintenanceForm.elements.message.value.trim();
            const maintenanceAt = selectedMaintenanceDate && maintenanceTime.value
                ? new Date(`${selectedMaintenanceDate}T${maintenanceTime.value}:00+08:00`)
                : null;
            const expiresAt = maintenanceExpiryDate.value && maintenanceExpiryTime.value
                ? new Date(`${maintenanceExpiryDate.value}T${maintenanceExpiryTime.value}:00+08:00`)
                : null;
            if (!message || !maintenanceAt || !expiresAt
                || Number.isNaN(maintenanceAt.getTime()) || Number.isNaN(expiresAt.getTime())) {
                setFormStatus(maintenanceStatus, 'Enter the notice text, select a maintenance date and time, and choose an expiry.', true);
                return;
            }
            if (maintenanceAt.getTime() <= Date.now() || expiresAt.getTime() <= Date.now()) {
                setFormStatus(maintenanceStatus, 'Maintenance and notice expiry times must be in the future (PHT).', true);
                return;
            }
            if (expiresAt.getTime() <= maintenanceAt.getTime()) {
                setFormStatus(maintenanceStatus, 'Maintenance must end after it starts (PHT).', true);
                return;
            }

            maintenanceSubmit.disabled = true;
            setFormStatus(maintenanceStatus, 'Publishing maintenance notice…');
            try {
                const response = await fetch(hostApiRoute(endpoints.maintenance), {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({
                        message,
                        maintenanceAt: maintenanceAt.toISOString(),
                        expiresAt: expiresAt.toISOString(),
                    }),
                });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                maintenanceForm.reset();
                selectedMaintenanceDate = '';
                delete maintenanceCalendar.dataset.selectedDate;
                maintenanceSelectionLabel.textContent = 'Select the expected maintenance date.';
                renderMaintenanceCalendar();
                setFormStatus(maintenanceStatus, 'Maintenance notice published.');
                await loadMaintenanceNotices();
            } catch (publishError) {
                setFormStatus(maintenanceStatus, `Unable to publish: ${publishError.message}`, true);
                console.error('Unable to publish maintenance notice:', publishError);
            } finally {
                maintenanceSubmit.disabled = false;
            }
        });
        replyForm.addEventListener('submit', async event => {
            event.preventDefault();
            const message = replyForm.elements.message.value.trim();
            if (!message || !selectedTicketId) return;
            replyButton.disabled = true;
            setFormStatus(replyStatus, 'Sending…');
            try {
                const response = await fetch(hostApiRoute(`/support/tickets/${selectedTicketId}/messages`), {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ message }),
                });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result?.error?.message || `HTTP ${response.status}`);
                replyForm.reset();
                setFormStatus(replyStatus, 'Reply sent.');
                await loadSupportTickets();
                if (selectedTicketId) await loadTicketThread(selectedTicketId);
            } catch (replyError) {
                setFormStatus(replyStatus, replyError.message || 'The reply could not be sent.', true);
                console.error('Unable to reply to student support ticket:', replyError);
            } finally {
                replyButton.disabled = false;
            }
        });
        const pollTimer = window.setInterval(() => {
            if (!document.body.contains(page)) {
                window.clearInterval(pollTimer);
                return;
            }
            if (activeTab === 'announcements' && activeWorkspaceView === 'tickets')
                void loadSupportTickets();
            if (activeTab === 'maintenance') void loadMaintenanceNotices();
        }, 10000);
        selectTab(activeTab);
    }

    function formatDateTime(value) {
        const date = new Date(value);
        return Number.isNaN(date.getTime()) ? '—' : date.toLocaleString();
    }

    function initializeTutors() {
        const cards = [...content.querySelectorAll('[data-tutor-card]')];
        if (!cards.length) return;
        const search = content.querySelector('[data-tutor-search]');
        const subject = content.querySelector('[data-tutor-subject]');
        const availability = content.querySelector('[data-tutor-availability]');
        const sort = content.querySelector('[data-tutor-sort]');
        const resultCount = content.querySelector('[data-tutor-results]');
        const empty = content.querySelector('[data-tutor-empty]');

        try {
            const favorites = readStored(keys.tutorFavorites, []);
            if (!Array.isArray(favorites) || favorites.some(id => typeof id !== 'string')) {
                throw new Error('Saved tutor favorites have an invalid format.');
            }
            content.querySelectorAll('[data-tutor-favorite]').forEach(button => {
                const favorite = favorites.includes(button.dataset.tutorFavorite);
                button.setAttribute('aria-pressed', String(favorite));
                button.textContent = favorite ? '★' : '☆';
            });
        } catch (error) {
            console.error('Unable to load saved tutor favorites:', error);
            setFormStatus(content.querySelector('[data-tutor-favorite-status]'), error.message, true);
        }

        const filterTutors = () => {
            const query = search.value.trim().toLocaleLowerCase();
            const selectedSubject = subject.value;
            const selectedAvailability = availability.value;
            const visibleCards = cards.filter(card => {
                const matchesQuery = !query || card.textContent.toLocaleLowerCase().includes(query);
                const matchesSubject = selectedSubject === 'all' || card.dataset.subjects.split(',').includes(selectedSubject);
                const matchesAvailability = selectedAvailability === 'all' || card.dataset.availability === selectedAvailability;
                card.hidden = !(matchesQuery && matchesSubject && matchesAvailability);
                return !card.hidden;
            });
            const mode = sort.value;
            visibleCards.sort((first, second) => {
                if (mode === 'rating') return Number(second.dataset.rating) - Number(first.dataset.rating);
                if (mode === 'name') return first.dataset.name.localeCompare(second.dataset.name);
                return Number(second.dataset.match) - Number(first.dataset.match);
            }).forEach(card => content.querySelector('[data-tutor-list]').append(card));
            resultCount.textContent = `Showing ${visibleCards.length} of ${cards.length} peer tutors`;
            empty.hidden = visibleCards.length > 0;
        };

        [search, subject, availability, sort].forEach(control => {
            control.addEventListener(control === search ? 'input' : 'change', filterTutors);
        });
        content.querySelector('[data-tutor-reset]')?.addEventListener('click', () => {
            search.value = '';
            subject.value = 'all';
            availability.value = 'all';
            sort.value = 'match';
            filterTutors();
            search.focus();
        });
        filterTutors();
    }

    function initializeTutees() {
        const cards = [...content.querySelectorAll('[data-tutee-card]')];
        if (!cards.length) return;
        const search = content.querySelector('[data-tutee-search]');
        const subject = content.querySelector('[data-tutee-subject]');
        const availability = content.querySelector('[data-tutee-availability]');
        const sort = content.querySelector('[data-tutee-sort]');
        const resultCount = content.querySelector('[data-tutee-results]');
        const empty = content.querySelector('[data-tutee-empty]');
        const list = content.querySelector('[data-tutee-list]');

        const filterTutees = () => {
            const query = search.value.trim().toLocaleLowerCase();
            const selectedSubject = subject.value;
            const selectedAvailability = availability.value;
            const visibleCards = cards.filter(card => {
                const matchesQuery = !query || card.textContent.toLocaleLowerCase().includes(query);
                const matchesSubject = selectedSubject === 'all' || card.dataset.subjects.split(',').includes(selectedSubject);
                const matchesAvailability = selectedAvailability === 'all' || card.dataset.availability === selectedAvailability;
                card.hidden = !(matchesQuery && matchesSubject && matchesAvailability);
                return !card.hidden;
            });
            if (sort.value === 'name') visibleCards.sort((first, second) => first.dataset.name.localeCompare(second.dataset.name));
            else if (sort.value === 'subject') visibleCards.sort((first, second) => first.dataset.subjects.localeCompare(second.dataset.subjects));
            else visibleCards.sort((first, second) => Number(first.dataset.recent) - Number(second.dataset.recent));
            visibleCards.forEach(card => list.append(card));
            resultCount.textContent = `Showing ${visibleCards.length} of ${cards.length} students seeking help`;
            empty.hidden = visibleCards.length > 0;
        };

        [search, subject, availability, sort].forEach(control => {
            control.addEventListener(control === search ? 'input' : 'change', filterTutees);
        });
        content.querySelector('[data-tutee-reset]')?.addEventListener('click', () => {
            search.value = '';
            subject.value = 'all';
            availability.value = 'all';
            sort.value = 'recent';
            filterTutees();
            search.focus();
        });
        filterTutees();
    }

    function initializeSessions() {
        const list = content.querySelector('[data-session-list]');
        if (!list) return;

        try {
            const statuses = readStored(keys.sessionStatuses, {});
            if (!statuses || typeof statuses !== 'object' || Array.isArray(statuses)) {
                throw new Error('Saved session statuses have an invalid format.');
            }
            list.querySelectorAll('[data-demo-session]').forEach(card => {
                const status = statuses[card.dataset.sessionId];
                if (['upcoming', 'completed', 'cancelled'].includes(status)) setSessionCardStatus(card, status);
            });

            const requests = readStored(keys.requests, []);
            if (!Array.isArray(requests)) throw new Error('Saved session requests have an invalid format.');
            requests.forEach(request => {
                if (!request || typeof request.id !== 'string' || typeof request.tutor !== 'string' ||
                    typeof request.subject !== 'string' || typeof request.preferredTime !== 'string') {
                    throw new Error('A saved session request has an invalid format.');
                }
                list.prepend(createSessionRequestCard(request));
            });
        } catch (error) {
            console.error('Unable to load session data:', error);
            const status = document.createElement('p');
            status.className = 'help-error';
            status.setAttribute('role', 'alert');
            status.textContent = error.message;
            list.prepend(status);
        }

        content.querySelector('[data-session-filter]')?.addEventListener('change', updateSessionList);
        updateSessionList();
    }

    function createSessionRequestCard(request) {
        const card = document.createElement('article');
        card.className = 'session-card';
        card.dataset.sessionCard = '';
        card.dataset.sessionId = request.id;
        card.dataset.status = request.status === 'cancelled' ? 'cancelled' : 'requested';
        card.dataset.sessionRequest = '';

        const dateBlock = document.createElement('div');
        dateBlock.className = 'session-date-block';
        const date = new Date(request.preferredTime);
        const day = document.createElement('span');
        day.textContent = Number.isNaN(date.getTime()) ? 'Date' : date.toLocaleDateString(undefined, { weekday: 'short' });
        const time = document.createElement('strong');
        time.textContent = Number.isNaN(date.getTime()) ? 'TBD' : date.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
        const monthDay = document.createElement('small');
        monthDay.textContent = Number.isNaN(date.getTime()) ? 'Requested' : date.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
        dateBlock.append(day, time, monthDay);

        const main = document.createElement('div');
        main.className = 'session-card-main';
        const top = document.createElement('div');
        top.className = 'session-card-top';
        const subject = document.createElement('span');
        subject.className = 'tag blue';
        subject.textContent = request.subject;
        const status = document.createElement('span');
        status.className = 'session-status';
        status.dataset.sessionStatusLabel = '';
        status.textContent = card.dataset.status === 'cancelled' ? 'Cancelled' : 'Pending response';
        const title = document.createElement('h3');
        const peer = document.createElement('p');
        peer.textContent = request.role === 'tutee' ? `Student seeking support: ${request.tutor}` : `Peer tutor: ${request.tutor}`;
        const note = document.createElement('p');
        note.className = 'session-card-note';
        note.textContent = request.note ? `Your note: ${request.note}` :
            request.role === 'tutee' ? 'Your offer is saved in this browser only.' : 'Your request is saved in this browser only.';
        const titleText = request.role === 'tutee'
            ? `${request.subject} peer support offer`
            : `${request.subject} tutoring request`;
        top.append(subject, status);
        title.textContent = titleText;
        main.append(top, title, peer, note);

        const actions = document.createElement('div');
        actions.className = 'session-card-actions';
        const cancel = document.createElement('button');
        cancel.className = 'text-button danger-text';
        cancel.type = 'button';
        cancel.dataset.sessionAction = 'cancel';
        cancel.textContent = request.role === 'tutee' ? 'Withdraw offer' : 'Cancel request';
        actions.append(cancel);
        card.append(dateBlock, main, actions);
        return card;
    }

    function setSessionCardStatus(card, status) {
        card.dataset.status = status;
        const label = card.querySelector('[data-session-status-label]');
        if (label) {
            label.textContent = status === 'upcoming' ? 'Upcoming' :
                status === 'completed' ? 'Completed' : status === 'cancelled' ? 'Cancelled' : 'Pending response';
        }
        const actions = card.querySelector('.session-card-actions');
        if (actions) {
            actions.hidden = status === 'completed' || status === 'cancelled';
        }
    }

    function updateSessionList() {
        const list = content.querySelector('[data-session-list]');
        if (!list) return;
        const cards = [...list.querySelectorAll('[data-session-card]')];
        const filter = content.querySelector('[data-session-filter]')?.value || 'all';
        const counts = { requested: 0, upcoming: 0, completed: 0, cancelled: 0 };
        let visible = 0;
        cards.forEach(card => {
            const status = card.dataset.status;
            if (counts[status] !== undefined) counts[status]++;
            const matches = filter === 'all' || status === filter;
            card.hidden = !matches;
            if (matches) visible++;
        });
        Object.entries(counts).forEach(([status, count]) => {
            const target = content.querySelector(`[data-session-stat="${status}"]`);
            if (target) target.textContent = String(count);
        });
        const empty = content.querySelector('[data-session-empty]');
        if (empty) empty.hidden = visible > 0;
    }

    function updateSessionStatus(card, status) {
        const id = card.dataset.sessionId;
        if (!id) return;
        try {
            if (card.hasAttribute('data-session-request')) {
                const requests = readStored(keys.requests, []);
                if (!Array.isArray(requests)) throw new Error('Saved session requests have an invalid format.');
                const updated = requests.map(request => request.id === id ? { ...request, status } : request);
                saveStored(keys.requests, updated);
            } else {
                const statuses = readStored(keys.sessionStatuses, {});
                if (!statuses || typeof statuses !== 'object' || Array.isArray(statuses)) {
                    throw new Error('Saved session statuses have an invalid format.');
                }
                statuses[id] = status;
                saveStored(keys.sessionStatuses, statuses);
            }
            setSessionCardStatus(card, status);
            updateSessionList();
            emit('pals:session-update', { sessionId: id, status });
        } catch (error) {
            console.error('Unable to update the session:', error);
            const feedback = content.querySelector('[data-session-status-message]');
            if (feedback) {
                feedback.textContent = error.message || 'Session could not be updated in browser storage.';
                feedback.hidden = false;
            }
        }
    }

    async function initializeHelp() {
        const faqList = content.querySelector('[data-help-faq-list]');
        const supportHost = content.querySelector('[data-help-support]');
        if (!faqList || !supportHost) return;

        try {
            const [faqResponse, supportResponse] = await Promise.all([
                fetch('faqs.html'),
                fetch('contactsupport.html')
            ]);
            if (!faqResponse.ok) throw new Error(`FAQ content request failed with status ${faqResponse.status}.`);
            if (!supportResponse.ok) throw new Error(`Support content request failed with status ${supportResponse.status}.`);

            const [faqMarkup, supportMarkup] = await Promise.all([faqResponse.text(), supportResponse.text()]);
            const faqDocument = new DOMParser().parseFromString(faqMarkup, 'text/html');
            const supportDocument = new DOMParser().parseFromString(supportMarkup, 'text/html');
            const categories = [...faqDocument.querySelectorAll('.faq-category')];
            const supportSections = ['.support-info', '.contact-card']
                .map(selector => supportDocument.querySelector(selector))
                .filter(Boolean);
            if (!categories.length || supportSections.length !== 2) {
                throw new Error('FAQ or support content is missing required page sections.');
            }

            faqList.replaceChildren(...categories.map(category => document.importNode(category, true)));
            supportHost.replaceChildren(...supportSections.map(section => document.importNode(section, true)));

            const noResults = document.createElement('p');
            noResults.className = 'empty-state help-no-results';
            noResults.textContent = 'No questions match your search. Try another keyword.';
            noResults.hidden = true;
            faqList.append(noResults);
            initializeHelpSearch(faqList, noResults);
        } catch (error) {
            console.error('Unable to load Help page content:', error);
            faqList.innerHTML = '<p class="help-error" role="alert">FAQ content could not be loaded. Please reload the Help page and try again.</p>';
            supportHost.innerHTML = '<p class="help-error" role="alert">Support information could not be loaded. Please reload the Help page and try again.</p>';
        }
    }

    function initializeHelpSearch(faqList, noResults) {
        const search = content.querySelector('[data-help-faq-search]');
        const count = content.querySelector('[data-help-faq-count]');
        const items = [...faqList.querySelectorAll('.faq-item')];
        const categories = [...faqList.querySelectorAll('.faq-category')];
        const filter = () => {
            const query = search.value.trim().toLocaleLowerCase();
            let visible = 0;
            categories.forEach(category => {
                const questions = [...category.querySelectorAll('.faq-item')];
                let categoryVisible = 0;
                questions.forEach(item => {
                    const matches = item.textContent.toLocaleLowerCase().includes(query);
                    item.hidden = !matches;
                    if (!matches) item.open = false;
                    if (matches) {
                        categoryVisible++;
                        visible++;
                    }
                });
                category.hidden = categoryVisible === 0;
            });
            count.textContent = query
                ? `${visible} ${visible === 1 ? 'question' : 'questions'} found`
                : `${items.length} questions across ${categories.length} topics`;
            noResults.hidden = visible > 0;
        };
        search.addEventListener('input', filter);
        filter();
    }

    function initializeHome() {
        const filters = content.querySelectorAll('[data-home-filter]');
        if (!filters.length) return;
        filters.forEach(button => button.addEventListener('click', () => {
            const subject = button.dataset.homeFilter;
            filters.forEach(filter => {
                const active = filter === button;
                filter.classList.toggle('active', active);
                filter.setAttribute('aria-pressed', String(active));
            });
            let visible = 0;
            content.querySelectorAll('[data-home-tutor]').forEach(card => {
                const matches = subject === 'all' || card.dataset.subjects.split(',').includes(subject);
                card.hidden = !matches;
                if (matches) visible++;
            });
            const empty = content.querySelector('[data-home-empty]');
            if (empty) empty.hidden = visible !== 0;
        }));
    }

    function initializeFeedback() {
        const list = content.querySelector('[data-feedback-list]');
        if (!list) return;
        const status = content.querySelector('[data-feedback-status]');

        try {
            const posts = readStored(keys.feedback, []);
            if (!Array.isArray(posts)) throw new Error('Saved feedback data has an invalid format.');
            posts.slice().reverse().forEach(post => list.prepend(createFeedbackCard(post)));

            const votes = readStored(keys.votes, []);
            if (!Array.isArray(votes)) throw new Error('Saved feedback votes have an invalid format.');
            votes.forEach(id => {
                const card = [...list.querySelectorAll('[data-feedback-id]')].find(item => item.dataset.feedbackId === id);
                const button = card?.querySelector('[data-feedback-vote]');
                if (!button) return;
                button.setAttribute('aria-pressed', 'true');
                const count = button.querySelector('[data-vote-count]');
                if (count) count.textContent = String(Number(count.textContent) + 1);
            });
            updateFeedbackCount();
        } catch (error) {
            console.error('Unable to initialize the feedback forum:', error);
            setFormStatus(status, error.message, true);
        }

        const filter = content.querySelector('[data-feedback-filter]');
        filter?.addEventListener('change', () => {
            const category = filter.value;
            let visible = 0;
            list.querySelectorAll('.feedback-card').forEach(card => {
                const matches = category === 'all' || card.dataset.category === category;
                card.hidden = !matches;
                if (matches) visible++;
            });
            const empty = list.querySelector('[data-feedback-empty]');
            if (empty) empty.hidden = visible !== 0;
        });
    }

    function createFeedbackCard(post) {
        const card = document.createElement('article');
        card.className = 'feedback-card';
        card.dataset.feedbackId = post.id;
        card.dataset.category = post.category;

        const vote = document.createElement('button');
        vote.className = 'feedback-vote';
        vote.type = 'button';
        vote.dataset.feedbackVote = '';
        vote.setAttribute('aria-label', `Vote for ${post.title}`);
        vote.setAttribute('aria-pressed', 'false');
        vote.innerHTML = '<span aria-hidden="true">▲</span><strong data-vote-count>0</strong><span>votes</span>';

        const body = document.createElement('div');
        body.className = 'feedback-card-body';
        const meta = document.createElement('div');
        meta.className = 'feedback-card-meta';
        const category = document.createElement('span');
        category.className = 'tag blue';
        category.textContent = post.category;
        const sample = document.createElement('span');
        sample.textContent = 'Community post';
        meta.append(category, sample);

        const title = document.createElement('h3');
        title.textContent = post.title;
        const description = document.createElement('p');
        description.textContent = post.description;
        const footer = document.createElement('div');
        footer.className = 'feedback-card-footer';
        footer.textContent = `Posted by ${post.author || 'You'} · Saved in this browser`;
        body.append(meta, title, description, footer);
        card.append(vote, body);
        return card;
    }

    function updateFeedbackCount() {
        const count = content.querySelector('[data-feedback-count]');
        const list = content.querySelector('[data-feedback-list]');
        if (count && list) count.textContent = String(list.querySelectorAll('.feedback-card').length);
    }

    function initializeProfile() {
        if (content.querySelector('[data-developer-email]')) {
            void loadDeveloperProfile();
            return;
        }
        const form = content.querySelector('[data-profile-form]');
        if (!form) return;
        const status = content.querySelector('[data-profile-status]');
        const defaultProfile = {
            displayName: form.elements.displayName.value,
            email: form.elements.email.value,
            grade: form.elements.grade.value,
            section: form.elements.section.value,
            bio: form.elements.bio.value,
            roles: [...form.querySelectorAll('[name="roles"]:checked')].map(input => input.value),
            subjects: [...form.querySelectorAll('[name="subjects"]:checked')].map(input => input.value)
        };
        let profile;
        try {
            profile = normalizeProfile(readStored(keys.profile, defaultProfile), defaultProfile);
            applyProfile(form, profile);
        } catch (error) {
            setFormStatus(status, error.message, true);
            profile = defaultProfile;
        }

        form.addEventListener('submit', event => {
            event.preventDefault();
            const updated = {
                displayName: form.elements.displayName.value.trim(),
                email: defaultProfile.email,
                grade: form.elements.grade.value,
                section: form.elements.section.value.trim(),
                bio: form.elements.bio.value.trim(),
                roles: [...form.querySelectorAll('[name="roles"]:checked')].map(input => input.value),
                subjects: [...form.querySelectorAll('[name="subjects"]:checked')].map(input => input.value)
            };
            if (!updated.displayName) {
                setFormStatus(status, 'Enter a display name before saving.', true);
                return;
            }
            try {
                saveStored(keys.profile, updated);
                profile = updated;
                applyProfile(form, profile);
                updateHeader(profile);
                setFormStatus(status, 'Profile saved on this browser. It is not synced to an account yet.');
                emit('pals:profile-save', { profile: updated });
            } catch (error) {
                console.error('Unable to save the profile:', error);
                setFormStatus(status, 'Profile could not be saved in browser storage.', true);
            }
        });

        content.querySelector('[data-reset-profile]')?.addEventListener('click', () => {
            try {
                localStorage.removeItem(keys.profile);
                profile = defaultProfile;
                applyProfile(form, profile);
                updateHeader(profile);
                setFormStatus(status, 'Demo profile restored.');
                emit('pals:profile-save', { profile: defaultProfile });
            } catch (error) {
                console.error('Unable to reset the profile:', error);
                setFormStatus(status, 'Demo profile could not be reset.', true);
            }
        });
    }

    async function loadDeveloperProfile() {
        try {
            const response = await fetch(developerRoute('/dev/profile'), { cache: 'no-store' });
            if (!response.ok) throw new Error(`HTTP ${response.status}`);
            const profile = (await response.json())?.data;
            const email = typeof profile?.email === 'string' ? profile.email : '';
            const displayName = typeof profile?.display_name === 'string' ? profile.display_name : email;
            content.querySelector('[data-developer-name]').textContent = displayName;
            content.querySelector('[data-developer-email]').textContent = email;
            content.querySelector('[data-developer-role]').textContent = profile.role;
            content.querySelector('[data-developer-role-detail]').textContent = profile.role;
            content.querySelector('[data-developer-environment]').textContent = profile.environment;
            content.querySelector('[data-developer-avatar]').textContent = initials(displayName);
        } catch {
            content.querySelector('[data-developer-name]').textContent = 'Session unavailable';
        }
    }

    function applyProfile(form, profile) {
        form.elements.displayName.value = profile.displayName || '';
        form.elements.grade.value = profile.grade || 'Grade 12';
        form.elements.section.value = profile.section || '';
        form.elements.bio.value = profile.bio || '';
        ['roles', 'subjects'].forEach(group => {
            const selected = Array.isArray(profile[group]) ? profile[group] : [];
            form.querySelectorAll(`[name="${group}"]`).forEach(input => {
                input.checked = selected.includes(input.value);
            });
        });

        const name = profile.displayName || 'J. Mike';
        const gradeSection = `${profile.grade || 'Grade 12'} · ${profile.section || 'Section not set'}`;
        content.querySelector('[data-profile-display-name]').textContent = name;
        content.querySelector('[data-profile-summary]').textContent = gradeSection;
        content.querySelector('[data-profile-avatar]').textContent = initials(name);
        content.querySelector('[data-profile-email]').textContent = profile.email || '';
        const interests = content.querySelector('[data-profile-interest-list]');
        interests.replaceChildren();
        (profile.subjects || []).forEach(subject => {
            const tag = document.createElement('span');
            tag.className = 'tag blue';
            tag.textContent = subject;
            interests.append(tag);
        });
        if (!profile.subjects?.length) interests.textContent = 'No interests selected yet.';
        updateHeader(profile);
    }

    function normalizeProfile(value, fallback) {
        if (!value || typeof value !== 'object' || Array.isArray(value)) {
            throw new Error('Saved profile data has an invalid format.');
        }
        const validRoles = ['tutee', 'tutor'];
        const validSubjects = ['Programming', 'Mathematics', 'Science', 'Research', 'Self improvement'];
        if (typeof value.displayName !== 'string' ||
            (value.grade !== 'Grade 11' && value.grade !== 'Grade 12') ||
            typeof value.section !== 'string' ||
            typeof value.bio !== 'string' ||
            !Array.isArray(value.roles) || value.roles.some(role => !validRoles.includes(role)) ||
            !Array.isArray(value.subjects) || value.subjects.some(subject => !validSubjects.includes(subject))) {
            throw new Error('Saved profile data has an invalid format.');
        }
        return {
            ...fallback,
            ...value,
            email: fallback.email,
            roles: [...new Set(value.roles)],
            subjects: [...new Set(value.subjects)]
        };
    }

    function openRequestDialog(peerName, role = 'tutor') {
        const dialog = content.querySelector('[data-request-dialog]');
        if (!dialog) return;
        const isTutee = role === 'tutee';
        dialog.dataset.requestRole = role;
        dialog.querySelector('[data-request-tutor-label]').textContent = isTutee
            ? `Offering peer support to ${peerName}`
            : `Requesting a session with ${peerName}`;
        dialog.querySelector('[data-request-tutor-id]').value = peerName;
        const status = dialog.querySelector('[data-request-status]');
        setFormStatus(status, '');
        dialog.showModal();
    }

    document.addEventListener('click', event => {
        const nav = event.target.closest('[data-navigate], .nav-item[data-page]');
        if (nav) {
            if (nav.closest('.sidebar') && window.matchMedia('(max-width: 768px)').matches) {
                shell?.classList.add('collapsed');
            }
            loadPage(nav.dataset.navigate || nav.dataset.page);
            return;
        }

        const requestButton = event.target.closest('[data-request-tutor], [data-request-tutee]');
        if (requestButton) {
            const role = requestButton.hasAttribute('data-request-tutee') ? 'tutee' : 'tutor';
            openRequestDialog(requestButton.dataset.requestTutor || requestButton.dataset.requestTutee, role);
            return;
        }

        const tutorDetails = event.target.closest('[data-tutor-details]');
        if (tutorDetails) {
            const details = tutorDetails.closest('[data-tutor-card]')?.querySelector('[data-tutor-extra]');
            if (details) {
                details.hidden = !details.hidden;
                tutorDetails.textContent = details.hidden ? 'About tutor' : 'Hide details';
            }
            return;
        }

        const favoriteButton = event.target.closest('[data-tutor-favorite]');
        if (favoriteButton) {
            toggleTutorFavorite(favoriteButton);
            return;
        }

        const sessionAction = event.target.closest('[data-session-action]');
        if (sessionAction) {
            const card = sessionAction.closest('[data-session-card]');
            if (card && sessionAction.dataset.sessionAction === 'cancel') updateSessionStatus(card, 'cancelled');
            else if (card && sessionAction.dataset.sessionAction === 'complete') updateSessionStatus(card, 'completed');
            return;
        }

        const closeDialog = event.target.closest('[data-close-dialog]');
        if (closeDialog) {
            closeDialog.closest('dialog')?.close();
            return;
        }

        const toggleFeedback = event.target.closest('[data-toggle-feedback-form]');
        if (toggleFeedback) {
            const composer = content.querySelector('[data-feedback-composer]');
            if (composer) {
                composer.hidden = !composer.hidden;
                if (!composer.hidden) composer.querySelector('input[name="title"]')?.focus();
            }
            return;
        }

        const voteButton = event.target.closest('[data-feedback-vote]');
        if (voteButton && content.contains(voteButton)) {
            toggleVote(voteButton);
        }
    });

    function toggleTutorFavorite(button) {
        const tutorId = button.dataset.tutorFavorite;
        if (!tutorId) return;
        try {
            const favorites = readStored(keys.tutorFavorites, []);
            if (!Array.isArray(favorites) || favorites.some(id => typeof id !== 'string')) {
                throw new Error('Saved tutor favorites have an invalid format.');
            }
            const selected = favorites.includes(tutorId);
            const updated = selected ? favorites.filter(id => id !== tutorId) : [...favorites, tutorId];
            saveStored(keys.tutorFavorites, updated);
            button.setAttribute('aria-pressed', String(!selected));
            button.textContent = selected ? '☆' : '★';
            button.setAttribute('aria-label', `${selected ? 'Save' : 'Remove'} ${button.closest('[data-tutor-card]').dataset.name} ${selected ? 'to' : 'from'} favorites`);
        } catch (error) {
            console.error('Unable to update tutor favorites:', error);
            const status = content.querySelector('[data-tutor-favorite-status]');
            if (status) {
                status.textContent = error.message || 'Favorite could not be saved in browser storage.';
                status.hidden = false;
            }
        }
    }

    function toggleVote(button) {
        const card = button.closest('[data-feedback-id]');
        const id = card?.dataset.feedbackId;
        const count = button.querySelector('[data-vote-count]');
        if (!id || !count) return;
        try {
            const votes = readStored(keys.votes, []);
            if (!Array.isArray(votes)) throw new Error('Saved feedback votes have an invalid format.');
            const selected = votes.includes(id);
            const nextVotes = selected ? votes.filter(vote => vote !== id) : [...votes, id];
            saveStored(keys.votes, nextVotes);
            button.setAttribute('aria-pressed', String(!selected));
            count.textContent = String(Math.max(0, Number(count.textContent) + (selected ? -1 : 1)));
        } catch (error) {
            console.error('Unable to update feedback vote:', error);
            const status = content.querySelector('[data-feedback-status]');
            setFormStatus(status, error.message || 'Vote could not be saved in browser storage.', true);
        }
    }

    content.addEventListener('submit', event => {
        const supportForm = event.target.closest('[data-help-support] #supportForm');
        if (supportForm) {
            event.preventDefault();
            const email = supportForm.elements.email;
            const status = supportForm.querySelector('#formStatus');
            if (!email.validity.valid || !email.value.trim().toLowerCase().endsWith('@cubao.sti.edu.ph')) {
                email.setCustomValidity('Use a valid @cubao.sti.edu.ph school email.');
                email.reportValidity();
                return;
            }
            email.setCustomValidity('');
            status.textContent = "The support form is not connected to a ticketing or email service yet, so your message has not been sent. Please contact the designated PALs support team through your school's approved channel.";
            return;
        }

        const requestForm = event.target.closest('[data-request-form]');
        if (requestForm) {
            event.preventDefault();
            const formData = new FormData(requestForm);
            const request = {
                id: crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(16).slice(2)}`,
                tutor: formData.get('tutorId'),
                role: requestForm.dataset.requestRole || 'tutor',
                subject: formData.get('subject'),
                preferredTime: formData.get('preferredTime'),
                note: formData.get('note'),
                createdAt: new Date().toISOString(),
                status: 'requested'
            };
            try {
                const requests = readStored(keys.requests, []);
                if (!Array.isArray(requests)) throw new Error('Saved session requests have an invalid format.');
                saveStored(keys.requests, [...requests, request]);
                setFormStatus(requestForm.querySelector('[data-request-status]'), request.role === 'tutee'
                    ? 'Offer saved in this browser only. It has not been sent to the student.'
                    : 'Request saved in this browser only. It has not been sent to the tutor.');
                emit(request.role === 'tutee' ? 'pals:offer-tutee-session' : 'pals:request-session', { request });
                requestForm.reset();
                window.setTimeout(() => requestForm.closest('dialog')?.close(), 1100);
            } catch (error) {
                console.error('Unable to save the session request:', error);
                setFormStatus(requestForm.querySelector('[data-request-status]'), error.message || 'Request could not be saved in browser storage.', true);
            }
            return;
        }

        const feedbackForm = event.target.closest('[data-feedback-form]');
        if (feedbackForm) {
            event.preventDefault();
            const formData = new FormData(feedbackForm);
            const post = {
                id: `post-${Date.now()}-${Math.random().toString(16).slice(2)}`,
                title: formData.get('title').toString().trim(),
                category: formData.get('category').toString(),
                description: formData.get('description').toString().trim(),
                author: 'You',
                createdAt: new Date().toISOString()
            };
            try {
                const posts = readStored(keys.feedback, []);
                if (!Array.isArray(posts)) throw new Error('Saved feedback data has an invalid format.');
                saveStored(keys.feedback, [...posts, post]);
                const list = content.querySelector('[data-feedback-list]');
                list.prepend(createFeedbackCard(post));
                updateFeedbackCount();
                feedbackForm.reset();
                setFormStatus(content.querySelector('[data-feedback-status]'), 'Post saved in this browser. It is not shared with other users yet.');
                emit('pals:feedback-create', { post });
            } catch (error) {
                console.error('Unable to save feedback:', error);
                setFormStatus(content.querySelector('[data-feedback-status]'), error.message || 'Post could not be saved in browser storage.', true);
            }
        }
    });

    content.addEventListener('input', event => {
        if (event.target.matches('[data-help-support] #supportEmail')) {
            event.target.setCustomValidity('');
        }
    });

    if (toggle && root && label) {
        const savedTheme = localStorage.getItem('theme');
        const prefersDark = window.matchMedia('(prefers-color-scheme: dark)').matches;
        const isDark = savedTheme === 'dark' || (!savedTheme && prefersDark);
        root.classList.toggle('dark', isDark);
        toggle.checked = isDark;
        label.textContent = isDark ? 'Dark' : 'Light';
        toggle.addEventListener('change', () => {
            const dark = toggle.checked;
            root.classList.toggle('dark', dark);
            label.textContent = dark ? 'Dark' : 'Light';
            localStorage.setItem('theme', dark ? 'dark' : 'light');
        });
    }

    if (window.matchMedia('(max-width: 768px)').matches) shell?.classList.add('collapsed');
    sidebarToggle?.addEventListener('click', () => shell?.classList.toggle('collapsed'));

    async function initializeDeveloperSession() {
        try {
            const response = await fetch(developerRoute('/dev/session'), { cache: 'no-store' });
            if (!response.ok) {
                window.location.assign('/');
                return false;
            }
            const result = await response.json();
            const email = result?.data?.email;
            if (typeof email !== 'string' || !email) throw new Error('Developer session response was invalid.');
            const canManageUsers = result?.data?.isPrivileged === true;
            document.querySelectorAll('[data-privileged-only]').forEach(item => {
                item.hidden = !canManageUsers;
            });
            updateHeader({ displayName: email, grade: 'Developer', section: 'API' });
            document.getElementById('developerLogout')?.addEventListener('click', async () => {
                await fetch(developerRoute('/dev/logout'), { method: 'POST' }).catch(() => {});
                window.location.assign('/');
            });
            const developerLogout = document.getElementById('developerLogout');
            developerLogout?.addEventListener('keydown', event => {
                if (event.key !== 'Enter' && event.key !== ' ') return;
                event.preventDefault();
                developerLogout.click();
            });
            return true;
        } catch (error) {
            console.error('Unable to verify the developer session:', error);
            window.location.assign('/');
            return false;
        }
    }

    if (!await initializeDeveloperSession()) return;
    loadPage('pages/analytics.html');
});
