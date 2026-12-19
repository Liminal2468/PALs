(() => {
    window.PalsLive = true;

    const api = async (path, options = {}) => {
        const headers = new Headers(options.headers || {});
        if (!(options.body instanceof FormData) && !headers.has('Content-Type')) {
            headers.set('Content-Type', 'application/json');
        }
        const response = await fetch(`/api/v1${path}`, {
            credentials: 'same-origin',
            cache: 'no-store',
            ...options,
            headers
        });
        const body = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(body?.error?.message || `Request failed (${response.status}).`);
        return body;
    };

    const escapeHtml = value => String(value ?? '').replace(/[&<>'"]/g, character => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', "'": '&#39;', '"': '&quot;' }[character]));
    const formatPhtDate = (date, options) => new Intl.DateTimeFormat(undefined, {
        timeZone: 'Asia/Manila',
        ...options
    }).format(date);
    const phtDateKey = date => {
        const parts = new Intl.DateTimeFormat('en-CA', {
            timeZone: 'Asia/Manila',
            year: 'numeric',
            month: '2-digit',
            day: '2-digit'
        }).formatToParts(date);
        const values = Object.fromEntries(parts.map(part => [part.type, part.value]));
        return `${values.year}-${values.month}-${values.day}`;
    };
    const safeResourceUrl = value => {
        if (typeof value !== 'string' || !URL.canParse(value)) return null;
        const url = new URL(value);
        return ['http:', 'https:'].includes(url.protocol) && !url.username && !url.password ? url.href : null;
    };
    const status = (element, message, error = false) => {
        if (!element) return;
        element.textContent = message;
        element.classList.toggle('form-status-error', error);
    };
    const initials = name => String(name || '').trim().split(/\s+/).slice(0, 2).map(part => part[0] || '').join('').toUpperCase();
    let currentAccount = null;
    let profileOnboardingPromise = null;
    let profileOnboardingShownFor = null;
    let sessionStatusPollTimer = null;
    let sessionStatusPollInFlight = false;
    let maintenanceToastPollTimer = null;
    let maintenanceToastRequestInFlight = false;
    let maintenanceToastMarkupPromise = null;
    let maintenanceChatPhase = 'none';
    const renderedMaintenanceNoticeIds = new Set();
    const dismissedMaintenanceNoticeIds = new Set();
    let activeAnalyticsPage = null;
    let activeAnalyticsPageStartedAt = 0;

    async function loadProfileOnboarding() {
        const host = document.querySelector('[data-profile-onboarding-host]');
        if (!host) throw new Error('The profile onboarding form is unavailable.');
        if (host.querySelector('[data-profile-onboarding-dialog]')) return;
        if (!profileOnboardingPromise) {
            profileOnboardingPromise = fetch('/components/usrprefs/modal.onboarding.html?v=profile-onboarding-component-v1', { cache: 'no-store' })
                .then(async response => {
                    if (!response.ok) throw new Error('The profile onboarding form could not be loaded.');
                    const markup = await response.text();
                    host.innerHTML = markup;
                    if (!host.querySelector('[data-profile-onboarding-dialog]')) {
                        throw new Error('The profile onboarding form is invalid.');
                    }
                })
                .catch(error => {
                    profileOnboardingPromise = null;
                    throw error;
                });
        }
        await profileOnboardingPromise;
    }

    async function loadMaintenanceToastMarkup() {
        const host = document.querySelector('[data-maintenance-toast-host]');
        if (!host) throw new Error('The maintenance notice host is unavailable.');
        if (host.querySelector('[data-maintenance-toast-stack]')) return;
        if (!maintenanceToastMarkupPromise) {
            maintenanceToastMarkupPromise = fetch('/components/maintenance/toast.post-maintenance.html?v=maintenance-lifecycle-v1', { cache: 'no-store' })
                .then(async response => {
                    if (!response.ok) throw new Error('The maintenance notice component could not be loaded.');
                    host.innerHTML = await response.text();
                    if (!host.querySelector('[data-maintenance-toast-stack] template[data-maintenance-toast-template]')) {
                        throw new Error('The maintenance notice component is invalid.');
                    }
                })
                .catch(error => {
                    maintenanceToastMarkupPromise = null;
                    throw error;
                });
        }
        await maintenanceToastMarkupPromise;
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

    function formatMaintenanceTime(item, phase) {
        const maintenanceAt = new Date(item.maintenance_at_utc);
        const expiresAt = new Date(item.expires_at_utc);
        if (Number.isNaN(maintenanceAt.getTime()) || Number.isNaN(expiresAt.getTime())) {
            throw new Error('A maintenance notice has an invalid time.');
        }
        const start = formatPhtDate(maintenanceAt, { dateStyle: 'medium', timeStyle: 'short' });
        const end = formatPhtDate(expiresAt, { dateStyle: 'medium', timeStyle: 'short' });
        if (phase === 'maintenance') return `Started ${start} · ends ${end} PHT`;
        if (phase === 'post_maintenance') return `Finished ${end} PHT`;
        return `Expected ${start} PHT`;
    }

    function applyMaintenanceChatState(phase, notice) {
        maintenanceChatPhase = phase;
        window.PalsMaintenanceState = { phase, notice };
        const chatNav = document.querySelector('.nav-item[data-page="messages"]');
        const locked = phase === 'maintenance';
        chatNav?.classList.toggle('is-maintenance-disabled', locked);
        chatNav?.setAttribute('aria-disabled', String(locked));
        chatNav?.setAttribute(
            'title',
            locked ? 'Chat is unavailable during scheduled maintenance.' : '');
        window.dispatchEvent(new CustomEvent('pals:maintenance-phase', {
            detail: { phase, notice }
        }));
    }

    function applyMaintenanceToastState(toast, item, phase) {
        const labels = {
            pre_maintenance: 'Scheduled maintenance',
            maintenance: 'Maintenance in progress',
            post_maintenance: 'Maintenance complete'
        };
        toast.dataset.maintenancePhase = phase;
        toast.classList.remove('is-pre_maintenance', 'is-maintenance', 'is-post_maintenance');
        toast.classList.add(`is-${phase}`);
        toast.querySelector('[data-maintenance-label]').textContent = labels[phase];
        toast.querySelector('[data-maintenance-author]').textContent = `Developer: ${item.author_name || 'PALs staff'}`;
        toast.querySelector('[data-maintenance-message]').textContent = item.message_body || '';
        const scheduledTime = toast.querySelector('[data-maintenance-time]');
        scheduledTime.dateTime = item.maintenance_at_utc;
        scheduledTime.textContent = formatMaintenanceTime(item, phase);
    }

    async function refreshMaintenanceToasts() {
        if (!currentAccount || maintenanceToastRequestInFlight || document.visibilityState === 'hidden') return;
        maintenanceToastRequestInFlight = true;
        try {
            await loadMaintenanceToastMarkup();
            const host = document.querySelector('[data-maintenance-toast-host]');
            const stack = host?.querySelector('[data-maintenance-toast-stack]');
            const template = stack?.querySelector('template[data-maintenance-toast-template]');
            if (!stack || !template) throw new Error('The maintenance notice component is invalid.');

            const result = await api('/maintenance/notices');
            if (!Array.isArray(result.items)) throw new Error('The maintenance notice response is invalid.');
            const phaseNotice = result.items
                .map(item => ({ item, phase: maintenanceNoticePhase(item) }))
                .find(entry => entry.phase === 'maintenance')
                || result.items
                    .map(item => ({ item, phase: maintenanceNoticePhase(item) }))
                    .find(entry => entry.phase === 'pre_maintenance')
                || result.items
                    .map(item => ({ item, phase: maintenanceNoticePhase(item) }))
                    .find(entry => entry.phase === 'post_maintenance');
            applyMaintenanceChatState(phaseNotice?.phase || 'none', phaseNotice?.item || null);
            const activeIds = new Set(result.items.map(item => String(item.id)));
            stack.querySelectorAll('[data-maintenance-toast]').forEach(toast => {
                if (activeIds.has(toast.dataset.maintenanceNoticeId)) return;
                renderedMaintenanceNoticeIds.delete(toast.dataset.maintenanceNoticeId);
                toast.remove();
            });

            for (const item of result.items) {
                const id = String(item.id ?? '');
                const phase = maintenanceNoticePhase(item);
                const dismissalKey = `${id}:${phase}`;
                if (!id || dismissedMaintenanceNoticeIds.has(dismissalKey)) continue;
                const existingToast = [...stack.querySelectorAll('[data-maintenance-toast]')]
                    .find(toast => toast.dataset.maintenanceNoticeId === id);
                if (existingToast) {
                    applyMaintenanceToastState(existingToast, item, phase);
                    continue;
                }
                if (renderedMaintenanceNoticeIds.has(id)) continue;
                const toast = template.content.firstElementChild?.cloneNode(true);
                if (!(toast instanceof HTMLElement)) throw new Error('The maintenance notice template is invalid.');
                toast.dataset.maintenanceNoticeId = id;
                applyMaintenanceToastState(toast, item, phase);
                toast.querySelector('[data-maintenance-dismiss]').addEventListener('click', () => {
                    dismissedMaintenanceNoticeIds.add(`${id}:${toast.dataset.maintenancePhase}`);
                    renderedMaintenanceNoticeIds.delete(id);
                    toast.remove();
                });
                stack.append(toast);
                renderedMaintenanceNoticeIds.add(id);
            }
        } catch (error) {
            console.error('Unable to load maintenance notices:', error);
        } finally {
            maintenanceToastRequestInFlight = false;
        }
    }

    function startMaintenanceNoticePolling() {
        if (maintenanceToastPollTimer) return;
        void refreshMaintenanceToasts();
        maintenanceToastPollTimer = window.setInterval(() => {
            void refreshMaintenanceToasts();
        }, 60_000);
        document.addEventListener('visibilitychange', () => {
            if (document.visibilityState === 'visible') void refreshMaintenanceToasts();
        });
    }

    async function refreshSessionWorkflow() {
        if (!currentAccount || sessionStatusPollInFlight || document.visibilityState === 'hidden') return;
        sessionStatusPollInFlight = true;
        try {
            const sessions = (await api('/sessions')).items || [];
            const activePage = document.querySelector('.nav-item.active')?.dataset.page;
            if (activePage === 'sessions') renderSessions(sessions);
            if (activePage === 'home') renderHomeSessions(sessions);
        } catch (error) {
            console.error('Unable to refresh session data:', error);
        } finally {
            sessionStatusPollInFlight = false;
        }
    }

    function startSessionStatusPolling() {
        if (sessionStatusPollTimer) return;
        void refreshSessionWorkflow();
        sessionStatusPollTimer = window.setInterval(() => {
            void refreshSessionWorkflow();
        }, 15000);
    }

    function hydrateTutorFavorites(list) {
        const favoriteStatus = document.querySelector('[data-tutor-favorite-status]');
        try {
            const stored = localStorage.getItem('pals:tutorFavorites');
            const favorites = stored === null ? [] : JSON.parse(stored);
            if (!Array.isArray(favorites) || favorites.some(id => typeof id !== 'string')) {
                throw new Error('Saved tutor favorites have an invalid format.');
            }
            list.querySelectorAll('[data-tutor-favorite]').forEach(button => {
                const favorite = favorites.includes(button.dataset.tutorFavorite);
                button.setAttribute('aria-pressed', String(favorite));
                button.textContent = favorite ? '★' : '☆';
            });
            if (favoriteStatus) favoriteStatus.hidden = true;
        } catch (error) {
            console.error('Unable to load saved tutor favorites:', error);
            status(favoriteStatus, error.message || 'Saved tutor favorites could not be loaded.', true);
            if (favoriteStatus) favoriteStatus.hidden = false;
        }
    }

    function bindDialogBackdropDismiss(root = document) {
        root.querySelectorAll('dialog.app-dialog').forEach(dialog => {
            if (dialog.dataset.backdropDismissBound || dialog.hasAttribute('data-profile-onboarding-dialog')) return;
            dialog.dataset.backdropDismissBound = 'true';
            dialog.addEventListener('click', event => {
                if (event.target === dialog) dialog.close();
            });
        });
    }

    async function trackPageView(pageUrl) {
        try {
            const consent = await api('/analytics/consent');
            if (!consent.consented) {
                activeAnalyticsPage = null;
                activeAnalyticsPageStartedAt = 0;
                return;
            }
            const now = Date.now();
            if (activeAnalyticsPage && activeAnalyticsPageStartedAt) {
                const durationSeconds = Math.min(86400, Math.floor((now - activeAnalyticsPageStartedAt) / 1000));
                if (durationSeconds > 0) {
                    await api('/analytics/events', {
                        method: 'POST',
                        body: JSON.stringify({
                            eventType: 'feature_view',
                            featureKey: activeAnalyticsPage,
                            durationSeconds
                        })
                    });
                }
            }
            await api('/analytics/events', {
                method: 'POST',
                body: JSON.stringify({ eventType: 'page_view', featureKey: pageUrl || 'home', durationSeconds: 0 })
            });
            activeAnalyticsPage = pageUrl || 'home';
            activeAnalyticsPageStartedAt = now;
        } catch (error) {
            console.error('Unable to record the PALs page view:', error);
        }
    };

    async function hydrateAccount() {
        try {
            await loadProfileOnboarding();
            const body = await api('/me');
            const account = body.account || body;
            currentAccount = account;
            startMaintenanceNoticePolling();
            let newAccountOnboardingEmail = null;
            try {
                newAccountOnboardingEmail = sessionStorage.getItem('pals:new-account-onboarding-email');
                if (newAccountOnboardingEmail !== null) {
                    sessionStorage.removeItem('pals:new-account-onboarding-email');
                }
            } catch (error) {
                console.error('Unable to read the new-account onboarding handoff:', error);
            }
            const isDummy = account.dummy === true || account.is_dummy === true || account.isDummy === true;
            document.querySelectorAll('[data-dummy-badge]').forEach(node => { node.hidden = !isDummy; });
            const firstName = account.first_name || account.firstName || '';
            const lastName = account.last_name || account.lastName || '';
            const middleInitial = account.middle_initial || account.middleInitial || '';
            const gradeValue = account.grade === 'College'
                ? 'College'
                : String(account.grade || '').replace(/^Grade\s+/i, '');
            const name = account.display_name || account.displayName || [firstName, middleInitial ? `${middleInitial}.` : '', lastName].filter(Boolean).join(' ') || account.email || 'Profile unavailable';
            const gradeSection = [account.grade, account.section].filter(value => typeof value === 'string' && value.trim()).join(' · ');
            const accountRoles = Array.isArray(account.roles) ? account.roles : [account.role].filter(Boolean);
            const displayRoles = accountRoles.filter(role => role === 'tutor' || role === 'tutee');
            const role = displayRoles.length
                ? displayRoles.map(value => value.charAt(0).toUpperCase() + value.slice(1)).join(' + ')
                : typeof account.role === 'string' && account.role
                    ? account.role.charAt(0).toUpperCase() + account.role.slice(1)
                : '';
            document.querySelectorAll('[data-profile-name], [data-profile-display-name]').forEach(node => node.textContent = name);
            document.querySelectorAll('[data-profile-email]').forEach(node => node.textContent = account.email || '');
            document.querySelectorAll('[data-profile-school-id]').forEach(node => node.textContent = account.school_id || account.schoolId || 'Not assigned');
            document.querySelectorAll('[data-profile-avatar], .header-user .avatar').forEach(node => node.textContent = initials(name));
            document.querySelectorAll('[data-profile-summary]').forEach(node => node.textContent = gradeSection || role);
            const headerName = document.querySelector('.header-user .user-name');
            if (headerName) headerName.textContent = name;
            const headerRole = document.querySelector('.header-user .user-role');
            if (headerRole) headerRole.textContent = gradeSection || role;
            document.querySelectorAll('[data-profile-role]').forEach(node => node.textContent = role ? `${role} profile` : 'PALs profile');
            const interests = document.querySelector('[data-profile-interest-list]');
            if (interests) {
                const subjects = Array.isArray(account.subjects) ? account.subjects : [];
                interests.replaceChildren(...(subjects.length
                    ? subjects.map(subject => {
                        const tag = document.createElement('span');
                        tag.className = 'tag blue';
                        tag.textContent = subject;
                        return tag;
                    })
                    : [Object.assign(document.createElement('span'), { textContent: 'No interests selected yet.' })]));
            }
            const form = document.querySelector('[data-profile-form]');
            if (form) {
                if (form.elements.firstName) form.elements.firstName.value = firstName;
                if (form.elements.middleInitial) form.elements.middleInitial.value = middleInitial;
                if (form.elements.lastName) form.elements.lastName.value = lastName;
                if (form.elements.email) form.elements.email.value = account.email || '';
                if (form.elements.grade) form.elements.grade.value = gradeValue;
                if (form.elements.section) form.elements.section.value = account.section || '';
                if (form.elements.bio) form.elements.bio.value = account.bio || '';
                const subjects = Array.isArray(account.subjects) ? account.subjects : [];
                const subjectGroup = form.querySelector('.profile-subjects');
                if (subjectGroup) {
                    const knownSubjects = new Set([...subjectGroup.querySelectorAll('[name="subjects"]')].map(input => input.value));
                    subjects.filter(subject => !knownSubjects.has(subject)).forEach(subject => {
                        const label = document.createElement('label');
                        const input = document.createElement('input');
                        input.type = 'checkbox';
                        input.name = 'subjects';
                        input.value = subject;
                        input.checked = true;
                        label.append(input, document.createTextNode(` ${subject}`));
                        subjectGroup.append(label);
                    });
                }
                form.querySelectorAll('[name="subjects"]').forEach(input => { input.checked = subjects.includes(input.value); });
            }
            document.querySelectorAll('[data-open-learning-request]').forEach(button => { button.hidden = !accountRoles.some(value => value === 'student' || value === 'tutee'); });
            const onboardingDialog = document.querySelector('[data-profile-onboarding-dialog]');
            const onboardingForm = onboardingDialog?.querySelector('[data-profile-onboarding]');
            const isProfileComplete = account.profile_complete === true || account.profileComplete === true;
            const onboardingEmail = String(account.email || '').trim().toLowerCase();
            const isNewAccount = onboardingEmail !== '' && newAccountOnboardingEmail === onboardingEmail;
            if (onboardingForm && !isProfileComplete && (isNewAccount || profileOnboardingShownFor === onboardingEmail)) {
                profileOnboardingShownFor = onboardingEmail;
                if (!onboardingDialog.dataset.escapeBlocked) {
                    onboardingDialog.addEventListener('cancel', event => event.preventDefault());
                    onboardingDialog.dataset.escapeBlocked = 'true';
                }
                onboardingForm.elements.firstName.value = firstName;
                onboardingForm.elements.middleInitial.value = middleInitial;
                onboardingForm.elements.lastName.value = lastName;
                onboardingForm.elements.email.value = account.email || '';
                onboardingForm.elements.schoolId.value = account.school_id || account.schoolId || 'Not assigned';
                onboardingForm.elements.section.value = account.section || '';
                onboardingForm.elements.grade.value = gradeValue;
                onboardingForm.elements.bio.value = account.bio || '';
                const selectedSubjects = Array.isArray(account.subjects) ? account.subjects : [];
                const subjectGroup = onboardingForm.querySelector('.profile-onboarding-interests');
                if (subjectGroup) {
                    const knownSubjects = new Set([...subjectGroup.querySelectorAll('[name="subjects"]')].map(input => input.value));
                    selectedSubjects.filter(subject => !knownSubjects.has(subject)).forEach(subject => {
                        const label = document.createElement('label');
                        const input = document.createElement('input');
                        input.type = 'checkbox';
                        input.name = 'subjects';
                        input.value = subject;
                        label.append(input, document.createTextNode(` ${subject}`));
                        subjectGroup.insertBefore(label, subjectGroup.querySelector('#profileOnboardingInterestsHelp'));
                    });
                }
                onboardingForm.querySelectorAll('[name="subjects"]').forEach(input => { input.checked = selectedSubjects.includes(input.value); });
                if (!onboardingDialog.open) onboardingDialog.showModal();
            } else {
                if (onboardingDialog?.open) onboardingDialog.close();
                if (isProfileComplete || profileOnboardingShownFor !== onboardingEmail) {
                    profileOnboardingShownFor = null;
                }
            }
            return account;
        } catch (error) {
            if (error.message.includes('Sign in')) {
                window.location.assign('/');
                return null;
            }
            console.error('Unable to hydrate the PALs profile:', error);
            currentAccount = null;
            document.querySelectorAll('[data-profile-name], [data-profile-display-name], .header-user .user-name').forEach(node => node.textContent = 'Profile unavailable');
            document.querySelectorAll('[data-profile-role], .header-user .user-role, [data-profile-summary]').forEach(node => node.textContent = '');
            document.querySelectorAll('[data-profile-avatar], .header-user .avatar').forEach(node => node.textContent = '?');
            const interests = document.querySelector('[data-profile-interest-list]');
            if (interests) interests.textContent = 'Profile interests are unavailable.';
            return null;
        }
    }

    function subjectCategories(subject) {
        const value = String(subject || '').toLowerCase();
        if (/program|computer|mobile app|coding/.test(value)) return 'programming';
        if (/math|calculus|statistic|algebra/.test(value)) return 'math';
        if (/science|physics|chemistry|biology/.test(value)) return 'science';
        if (/self[-\s]?improvement|personal development/.test(value)) return 'self-improvement';
        if (/culture|humanit/.test(value)) return 'humanities';
        if (/research|communication/.test(value)) return 'research';
        return 'all';
    }

    function recommendationCard(item, kind, home = false, groupedSubjects = []) {
        const name = item.candidateName || 'PALs learner';
        const role = item.candidateRole;
        const isTutorCandidate = role === 'tutor';
        const isSelf = currentAccount?.id != null && String(currentAccount.id) === String(item.candidateUserId);
        const score = Math.round(Number(item.score) || 0);
        const subjects = [...new Set((groupedSubjects.length ? groupedSubjects : [item.subject])
            .filter(subject => typeof subject === 'string' && subject.trim()))];
        const categories = [...new Set(subjects.map(subjectCategories).filter(category => category !== 'all'))];
        const className = kind === 'tutor' ? 'data-tutor-card' : 'data-tutee-card';
        const homeAttribute = home ? 'data-home-tutor' : '';
        const callToAction = isSelf ? 'Your account' : isTutorCandidate ? 'Request session' : 'Offer peer support';
        const profile = [item.grade ? `Grade ${item.grade}` : '', item.strand || ''].filter(Boolean).join(' · ');
        const proficiency = Number(item.learnerProficiency);
        const badge = isTutorCandidate ? `${score}% match` : 'Open request';
        const description = isTutorCandidate
            ? `Verified peer tutor${Number.isInteger(Number(item.tutorProficiency)) ? ` · Proficiency ${Number(item.tutorProficiency)}/5` : ''}`
            : item.requestedHelp || 'Open request for peer learning support.';
        const meta = isTutorCandidate
            ? profile || 'Verified peer tutor'
            : `Open learning request${Number.isInteger(proficiency) && proficiency >= 1 && proficiency <= 5 ? ` · Current proficiency ${proficiency}/5` : ''}`;
        const reportAction = isSelf ? '' : `<button class="report-user-button" type="button" data-report-user
            data-report-user-id="${escapeHtml(item.candidateUserId)}"
            data-report-user-name="${escapeHtml(name)}">Report user</button>`;
        const favorite = isTutorCandidate && !home
            ? `<button class="favorite-button" type="button" data-tutor-favorite="${escapeHtml(item.candidateUserId)}" aria-pressed="false" aria-label="Save ${escapeHtml(name)} to favorites">☆</button>`
            : '';
        const details = isTutorCandidate && !home
            ? `<div class="tutor-extra" data-tutor-extra hidden><strong>About this peer match</strong><p>${escapeHtml(item.explanation || description)}</p></div>`
            : '';
        return `<article class="tutor-card ${home ? 'home-tutor-card' : 'tutor-directory-card'}" ${className} ${homeAttribute} data-name="${escapeHtml(name)}" data-subjects="${escapeHtml(categories.join(','))}" data-match="${score}">
            <div class="t-av ${isTutorCandidate ? 'blue' : 'teal'}">${escapeHtml(initials(name) || '?')}</div>
            <div class="${home ? 'home-tutor-main' : 'tutor-profile-main'}">
                <div class="tutor-card-title"><h2 class="t-name">${escapeHtml(name)}</h2>${!isTutorCandidate && profile ? `<span class="tag blue">${escapeHtml(profile)}</span>` : favorite}</div>
                <div class="t-meta">${escapeHtml(meta)}</div>
                <p class="tutor-bio">${escapeHtml(description)}</p>
                <div class="t-tags">${subjects.map((subject, index) => `<span class="tag ${index % 2 ? 'teal' : 'blue'}">${escapeHtml(subject)}</span>`).join('')}</div>
                ${details}
            </div>
            <div class="${home ? 'home-tutor-actions' : 'tutor-card-actions'}">
                <span class="mbadge ${isTutorCandidate && score >= 80 ? 'high' : 'med'}">${badge}</span>
                ${isTutorCandidate && !home ? `<button class="text-button" type="button" data-tutor-details>About tutor</button>` : ''}
                <button class="req-btn" type="button" data-live-connect
                    data-request-id="${escapeHtml(item.requestId)}"
                    data-candidate-user-id="${escapeHtml(item.candidateUserId)}"
                    data-candidate-name="${escapeHtml(name)}"
                    data-candidate-role="${escapeHtml(role)}"
                    data-subject="${escapeHtml(item.subject)}" ${isSelf ? 'disabled aria-label="Cannot connect with your own account"' : ''}>${callToAction}</button>
                ${reportAction}
            </div>
        </article>`;
    }

    const userReportDialog = document.querySelector('[data-user-report-dialog]');
    const userReportForm = userReportDialog?.querySelector('[data-user-report-form]');
    document.addEventListener('click', event => {
        const button = event.target instanceof Element ? event.target.closest('[data-report-user]') : null;
        if (!button || !userReportDialog || !userReportForm) return;
        userReportForm.elements.namedItem('reportedUserId').value = button.dataset.reportUserId || '';
        userReportForm.elements.namedItem('reportedUserName').value = button.dataset.reportUserName || '';
        userReportForm.elements.namedItem('conversationId').value = button.dataset.reportConversationId || '';
        userReportForm.elements.namedItem('messageId').value = button.dataset.reportMessageId || '';
        userReportForm.querySelector('[data-user-report-label]').textContent =
            `Report ${button.dataset.reportUserName || 'this user'}`;
        userReportForm.elements.namedItem('offenseCode').value = '';
        userReportForm.elements.namedItem('details').value = '';
        userReportForm.querySelector('[data-user-report-status]').textContent = '';
        userReportDialog.showModal();
    });
    userReportDialog?.querySelectorAll('[data-user-report-close]').forEach(button => {
        button.addEventListener('click', () => userReportDialog.close());
    });
    userReportForm?.addEventListener('submit', async event => {
        event.preventDefault();
        const submit = userReportForm.querySelector('[data-user-report-submit]');
        const formStatus = userReportForm.querySelector('[data-user-report-status]');
        submit.disabled = true;
        status(formStatus, 'Submitting report…');
        try {
            const form = new FormData(userReportForm);
            await api('/reports', {
                method: 'POST',
                body: JSON.stringify({
                    reportedUserId: Number(form.get('reportedUserId')),
                    offenseCode: form.get('offenseCode'),
                    details: form.get('details'),
                    conversationId: form.get('conversationId') ? Number(form.get('conversationId')) : null,
                    messageId: form.get('messageId') ? Number(form.get('messageId')) : null
                })
            });
            status(formStatus, 'Report submitted for review.');
            userReportForm.reset();
        } catch (error) {
            status(formStatus, `Unable to submit report: ${error.message}`, true);
        } finally {
            submit.disabled = false;
        }
    });

    function canCreateLearningRequests(account) {
        const roles = Array.isArray(account?.roles) ? account.roles : [account?.role];
        return roles.some(role => role === 'student' || role === 'tutor' || role === 'tutee');
    }

    function renderMyLearningRequests(items) {
        const section = document.querySelector('[data-my-learning-requests]');
        if (!section) return;
        const list = section.querySelector('[data-my-learning-request-list]');
        const empty = section.querySelector('[data-my-learning-requests-empty]');
        if (!list || !empty) return;

        const openRequests = items.filter(item => item.request_status === 'open');
        list.innerHTML = openRequests.map(item => {
            const createdAt = item.created_at ? new Date(item.created_at) : null;
            const date = createdAt && !Number.isNaN(createdAt.getTime())
                ? createdAt.toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' })
                : '';
            const proficiency = Number(item.current_proficiency);
            return `<article class="my-learning-request">
                <div class="my-learning-request-heading">
                    <h3>${escapeHtml(item.subject || 'Subject not listed')}</h3>
                    <span class="tag blue">Open</span>
                </div>
                <p>${escapeHtml(item.requested_help || 'No details added.')}</p>
                <div class="my-learning-request-meta">
                    ${date ? `<span>Posted ${escapeHtml(date)}</span>` : ''}
                    ${Number.isInteger(proficiency) && proficiency >= 1 && proficiency <= 5 ? `<span>Proficiency ${proficiency}/5</span>` : ''}
                </div>
                <button class="text-button" type="button" data-delete-learning-request="${escapeHtml(item.id)}">Delete request</button>
            </article>`;
        }).join('');
        empty.textContent = openRequests.length ? '' : 'You don’t have any open learning requests yet.';
        empty.hidden = openRequests.length > 0;
        list.hidden = openRequests.length === 0;
    }

    function renderTutorCards(items) {
        const list = document.querySelector('[data-tutor-list]');
        if (!list) return;
        const empty = document.querySelector('[data-tutor-empty]');
        const count = document.querySelector('[data-tutor-count]');
        const entries = groupTutorRecommendations(items);
        if (count) count.textContent = String(entries.length);
        document.querySelectorAll('[data-open-learning-request]').forEach(button => { button.hidden = false; });
        list.innerHTML = entries.map(({ item, subjects }) => recommendationCard(item, 'tutor', false, subjects)).join('');
        hydrateTutorFavorites(list);
        if (empty) {
            empty.textContent = entries.length ? 'No tutors match those filters.' : 'No verified peer tutors match your open learning requests yet. Post a request to find a tutor.';
            empty.hidden = entries.length > 0;
        }
        bindDirectoryFilter('tutor');
    }

    function groupTutorRecommendations(items) {
        const tutors = new Map();
        items.forEach(item => {
            const key = String(item.candidateUserId);
            const existing = tutors.get(key);
            if (!existing) {
                tutors.set(key, { item, subjects: [item.subject].filter(Boolean) });
                return;
            }
            if (Number(item.score) > Number(existing.item.score)) existing.item = item;
            if (item.subject && !existing.subjects.includes(item.subject)) existing.subjects.push(item.subject);
        });
        return [...tutors.values()];
    }

    function renderTutees(items) {
        const list = document.querySelector('[data-tutee-list]');
        if (!list) return;
        const empty = document.querySelector('[data-tutee-empty]');
        const count = document.querySelector('[data-tutee-count]');
        if (count) count.textContent = String(items.length);
        list.innerHTML = items.map(item => recommendationCard(asTuteeRecommendation(item), 'tutee')).join('');
        if (empty) {
            empty.textContent = items.length ? 'No requests match those filters.' : 'There are no open learning requests right now.';
            empty.hidden = items.length > 0;
        }
        bindDirectoryFilter('tutee');
    }

    function asTuteeRecommendation(item) {
        return {
            candidateUserId: item.user_id,
            candidateName: item.display_name,
            candidateRole: 'tutee',
            requestId: item.request_id,
            subject: item.subject,
            requestedHelp: item.requested_help,
            learnerProficiency: item.current_proficiency,
            grade: item.grade_level,
            strand: item.strand,
            score: 0
        };
    }

    function renderHomeTutors(items) {
        const list = document.querySelector('.home-tutor-grid');
        if (!list) return;
        const entries = groupTutorRecommendations(items).slice(0, 4);
        const title = document.querySelector('#matchesTitle');
        if (title) title.textContent = 'Recommended peer tutors';
        const section = list.closest('.home-section');
        section?.querySelectorAll('[data-home-filter]').forEach(button => {
            const isAll = button.dataset.homeFilter === 'all';
            button.classList.toggle('active', isAll);
            button.setAttribute('aria-pressed', String(isAll));
        });
        const description = section?.querySelector('.topbar-sub');
        if (description) description.textContent = 'Browse tutors recommended from your learning requests.';
        const browse = section?.querySelector('[data-navigate="tutors"]');
        if (browse) browse.textContent = 'Browse tutors';
        const filters = section?.querySelector('.home-filters');
        if (filters) filters.setAttribute('aria-label', 'Filter tutor matches by subject');
        list.innerHTML = entries.map(({ item, subjects }) => recommendationCard(item, 'tutor', true, subjects)).join('');
        const empty = document.createElement('p');
        empty.className = 'empty-state';
        empty.dataset.homeEmpty = '';
        empty.hidden = entries.length > 0;
        empty.textContent = entries.length
            ? 'No tutors match this subject yet.'
            : 'No verified peer tutors match your open learning requests yet. Post a request to find tutor matches.';
        list.append(empty);
        bindHomeTutorFilters();
    }

    function bindHomeTutorFilters() {
        document.querySelectorAll('[data-home-filter]').forEach(button => {
            if (button.dataset.homeFilterBound) return;
            button.dataset.homeFilterBound = 'true';
            button.addEventListener('click', () => {
                const selected = button.dataset.homeFilter || 'all';
                document.querySelectorAll('[data-home-filter]').forEach(filter => {
                    const isSelected = filter === button;
                    filter.classList.toggle('active', isSelected);
                    filter.setAttribute('aria-pressed', String(isSelected));
                });
                const cards = [...document.querySelectorAll('.home-tutor-grid [data-home-tutor]')];
                const visible = cards.filter(card => {
                    const matches = selected === 'all' || (card.dataset.subjects || '').split(',').includes(selected);
                    card.hidden = !matches;
                    return matches;
                }).length;
                const empty = document.querySelector('[data-home-empty]');
                if (empty) {
                    empty.hidden = visible > 0;
                    if (cards.length && visible === 0)
                        empty.textContent = `No recommended tutors match ${button.textContent.trim()} yet.`;
                }
            });
        });
    }

    function bindDirectoryFilter(kind) {
        const isTutor = kind === 'tutor';
        const list = document.querySelector(isTutor ? '[data-tutor-list]' : '[data-tutee-list]');
        const search = document.querySelector(isTutor ? '[data-tutor-search]' : '[data-tutee-search]');
        const subject = document.querySelector(isTutor ? '[data-tutor-subject]' : '[data-tutee-subject]');
        const sort = document.querySelector(isTutor ? '[data-tutor-sort]' : '[data-tutee-sort]');
        const result = document.querySelector(isTutor ? '[data-tutor-results]' : '[data-tutee-results]');
        const empty = document.querySelector(isTutor ? '[data-tutor-empty]' : '[data-tutee-empty]');
        if (!list || !search || !subject || !sort || !result || !empty || list.dataset.liveFilterBound) return;
        list.dataset.liveFilterBound = 'true';
        const filter = () => {
            const cards = [...list.querySelectorAll(isTutor ? '[data-tutor-card]' : '[data-tutee-card]')];
            const query = search.value.trim().toLocaleLowerCase();
            const selectedSubject = subject.value;
            const visible = cards.filter(card => {
                const matchesQuery = !query || card.textContent.toLocaleLowerCase().includes(query);
                const matchesSubject = selectedSubject === 'all' || (card.dataset.subjects || '').split(',').includes(selectedSubject);
                card.hidden = !(matchesQuery && matchesSubject);
                return !card.hidden;
            });
            if (sort.value === 'name') visible.sort((first, second) => (first.dataset.name || '').localeCompare(second.dataset.name || ''));
            else if (isTutor) visible.sort((first, second) => Number(second.dataset.match) - Number(first.dataset.match));
            visible.forEach(card => list.append(card));
            result.textContent = `Showing ${visible.length} of ${cards.length} ${currentAccount?.role === 'tutor' && isTutor ? 'verified peer tutors' : isTutor ? 'peer tutors' : 'students seeking help'}`;
            empty.hidden = visible.length > 0;
        };
        [search, subject, sort].forEach(control => control.addEventListener(control === search ? 'input' : 'change', filter));
        document.querySelector(isTutor ? '[data-tutor-reset]' : '[data-tutee-reset]')?.addEventListener('click', () => {
            search.value = '';
            subject.value = 'all';
            sort.value = isTutor ? 'match' : 'recent';
            filter();
            search.focus();
        });
        filter();
    }

    function renderSessions(items) {
        const list = document.querySelector('[data-session-list]');
        if (!list) return;
        list.innerHTML = items.length ? items.map(item => {
            const rawStatus = item.session_status;
            const status = rawStatus === 'confirmed' ? 'upcoming' : rawStatus === 'no_show' ? 'cancelled' : rawStatus;
            const date = new Date(item.scheduled_start_utc);
            const dateKey = Number.isNaN(date.getTime())
                ? ''
                : phtDateKey(date);
            const peerPrefix = item.peer_role === 'tutor' ? 'Peer tutor' : 'Learner';
            const peer = item.peer_name ? `<p>${peerPrefix}: ${escapeHtml(item.peer_name)}</p>` : '';
            const actions = status === 'upcoming'
                ? '<div class="session-card-actions"><button class="text-button" type="button" data-session-action="complete">Mark complete</button><button class="text-button danger-text" type="button" data-session-action="cancel">Cancel</button></div>'
                : status === 'requested'
                    ? item.current_participation_status === 'invited'
                        ? item.current_participant_role === 'tutee'
                            ? '<div class="session-card-actions"><button class="text-button" type="button" data-session-action="respond">Respond in chat</button></div>'
                            : '<div class="session-card-actions"><button class="text-button" type="button" data-session-action="confirm">Confirm session</button><button class="text-button danger-text" type="button" data-session-action="decline">Decline</button></div>'
                        : '<div class="session-card-actions"><button class="text-button danger-text" type="button" data-session-action="cancel">Withdraw request</button></div>'
                    : '';
            const statusLabel = rawStatus === 'requested' ? 'Awaiting response' : rawStatus === 'confirmed' ? 'Confirmed' : rawStatus === 'no_show' ? 'No-show' : rawStatus;
            const dateParts = Number.isNaN(date.getTime()) ? [] : new Intl.DateTimeFormat(undefined, {
                timeZone: 'Asia/Manila',
                hour: 'numeric',
                minute: '2-digit',
                hour12: true
            }).formatToParts(date);
            const timeHour = dateParts.find(part => part.type === 'hour')?.value || '';
            const timeMinute = dateParts.find(part => part.type === 'minute')?.value || '';
            const time = timeHour && timeMinute ? `${timeHour}:${timeMinute}` : '';
            const period = dateParts.find(part => part.type === 'dayPeriod')?.value || '';
            const dateLabel = Number.isNaN(date.getTime())
                ? 'Date TBD'
                : dateKey === phtDateKey(new Date())
                    ? 'Today'
                    : formatPhtDate(date, { weekday: 'short' });
            const fullDateTime = Number.isNaN(date.getTime()) ? '' : `${formatPhtDate(date, { dateStyle: 'medium', timeStyle: 'short' })} PHT`;
            return `<article class="session-card" tabindex="0" aria-keyshortcuts="Shift+F10" data-session-card data-live-session data-session-id="${escapeHtml(item.id)}" data-request-id="${escapeHtml(item.learning_request_id || '')}" data-conversation-id="${escapeHtml(item.conversation_id || '')}" data-session-date="${escapeHtml(dateKey)}" data-status="${escapeHtml(status)}" data-session-role="${escapeHtml(item.current_participant_role || '')}" data-session-created="${escapeHtml(item.created_at || '')}" data-session-start="${escapeHtml(item.scheduled_start_utc || '')}" data-session-end="${escapeHtml(item.scheduled_end_utc || '')}" data-session-subject="${escapeHtml(item.subject || '')}" data-session-peer="${escapeHtml(item.peer_name || '')}"><div class="session-date-block"><span>${escapeHtml(dateLabel)}</span><strong>${escapeHtml(time)}</strong><small>${escapeHtml(period)}</small></div><div class="session-card-main"><div class="session-card-top"><span class="tag blue">${escapeHtml(item.subject)}</span><span class="session-status" data-session-status-label>${escapeHtml(statusLabel)}</span></div><h3>${escapeHtml(item.subject)}</h3>${peer}<p>${escapeHtml(fullDateTime)}</p></div>${actions}</article>`;
        }).join('') : '';
        list.insertAdjacentHTML('beforeend', '<p class="empty-state" data-session-empty hidden>No sessions in this view yet. Find a peer match to get started.</p>');
        document.querySelector('[data-session-filter]')?.dispatchEvent(new Event('change'));
        window.dispatchEvent(new CustomEvent('pals:sessions-updated'));
        initializeSessionRescheduling(list);
    }

    function initializeSessionRescheduling(list) {
        const menu = document.querySelector('[data-session-context-menu]');
        const dialog = document.querySelector('[data-session-reschedule-dialog]');
        const form = dialog?.querySelector('[data-session-reschedule-form]');
        const timeInput = form?.elements.scheduledStart;
        const policy = dialog?.querySelector('[data-session-reschedule-policy]');
        const formStatus = dialog?.querySelector('[data-session-reschedule-status]');
        const submit = dialog?.querySelector('[data-session-reschedule-submit]');
        if (!menu || !dialog || !form || !timeInput || !policy || !formStatus || !submit) return;
        if (list.dataset.reschedulingBound) return;
        list.dataset.reschedulingBound = 'true';

        let selectedCard = null;
        const hideMenu = () => {
            menu.hidden = true;
            selectedCard = null;
        };
        const canReschedule = card => {
            if (!['requested', 'upcoming'].includes(card.dataset.status)) return false;
            const createdAt = Date.parse(card.dataset.sessionCreated);
            if (!Number.isFinite(createdAt)) return false;
            const elapsed = Date.now() - createdAt;
            return card.dataset.sessionRole === 'tutor'
                ? elapsed >= 0 && elapsed <= 5 * 60 * 1000
                : card.dataset.sessionRole === 'tutee' && elapsed >= 5 * 60 * 1000;
        };
        const phtInputValue = value => {
            const date = new Date(value);
            if (Number.isNaN(date.getTime())) return '';
            const parts = Object.fromEntries(new Intl.DateTimeFormat('en-CA', {
                timeZone: 'Asia/Manila',
                year: 'numeric',
                month: '2-digit',
                day: '2-digit',
                hour: '2-digit',
                minute: '2-digit',
                hourCycle: 'h23'
            }).formatToParts(date).map(part => [part.type, part.value]));
            return `${parts.year}-${parts.month}-${parts.day}T${parts.hour}:${parts.minute}`;
        };
        const openEditor = card => {
            selectedCard = card;
            const role = card.dataset.sessionRole;
            timeInput.value = phtInputValue(card.dataset.sessionStart);
            const maximum = new Date(Date.now() + 16 * 24 * 60 * 60 * 1000);
            const currentStart = new Date(card.dataset.sessionStart);
            if (role === 'tutor') {
                timeInput.min = phtInputValue(new Date(Date.now() + 60 * 1000));
                timeInput.max = phtInputValue(maximum);
                policy.textContent = 'Tutors may reschedule during the first 5 minutes, up to 16 days from now.';
            } else {
                const lowerBound = new Date(Math.max(Date.now() + 60 * 1000, currentStart.getTime() - 24 * 60 * 60 * 1000));
                const upperBound = new Date(currentStart.getTime() + 24 * 60 * 60 * 1000);
                timeInput.min = phtInputValue(lowerBound);
                timeInput.max = phtInputValue(upperBound);
                policy.textContent = 'Tutees may reschedule after the request has been active for 5 minutes, within 24 hours of its current start time.';
            }
            form.reset();
            timeInput.value = phtInputValue(card.dataset.sessionStart);
            status(formStatus, '');
            dialog.showModal();
            timeInput.focus();
        };

        list.addEventListener('contextmenu', event => {
            const card = event.target.closest('[data-live-session]');
            if (!card || !canReschedule(card)) return;
            event.preventDefault();
            selectedCard = card;
            menu.hidden = false;
            const bounds = menu.getBoundingClientRect();
            menu.style.left = `${Math.max(8, Math.min(event.clientX, window.innerWidth - bounds.width - 8))}px`;
            menu.style.top = `${Math.max(8, Math.min(event.clientY, window.innerHeight - bounds.height - 8))}px`;
            menu.querySelector('[data-session-reschedule-open]')?.focus();
        });
        list.addEventListener('keydown', event => {
            if (event.key !== 'ContextMenu' && !(event.shiftKey && event.key === 'F10')) return;
            const card = event.target.closest('[data-live-session]');
            if (!card || !canReschedule(card)) return;
            event.preventDefault();
            selectedCard = card;
            menu.hidden = false;
            const bounds = card.getBoundingClientRect();
            menu.style.left = `${Math.max(8, Math.min(bounds.left, window.innerWidth - menu.offsetWidth - 8))}px`;
            menu.style.top = `${Math.max(8, Math.min(bounds.bottom, window.innerHeight - menu.offsetHeight - 8))}px`;
            menu.querySelector('[data-session-reschedule-open]')?.focus();
        });
        menu.querySelector('[data-session-reschedule-open]')?.addEventListener('click', () => {
            const card = selectedCard;
            hideMenu();
            if (card && canReschedule(card)) openEditor(card);
        });
        if (!document.documentElement.dataset.sessionMenuDismissBound) {
            document.documentElement.dataset.sessionMenuDismissBound = 'true';
            document.addEventListener('click', event => {
                const activeMenu = document.querySelector('[data-session-context-menu]');
                if (activeMenu && !activeMenu.hidden && !activeMenu.contains(event.target)) {
                    activeMenu.hidden = true;
                }
            });
            document.addEventListener('keydown', event => {
                const activeMenu = document.querySelector('[data-session-context-menu]');
                if (event.key === 'Escape' && activeMenu && !activeMenu.hidden) {
                    activeMenu.hidden = true;
                }
            });
        }
        dialog.querySelectorAll('[data-session-reschedule-close], [data-session-reschedule-cancel]').forEach(button => {
            button.addEventListener('click', () => dialog.close());
        });
        form.addEventListener('submit', async event => {
            event.preventDefault();
            if (!selectedCard || !canReschedule(selectedCard)) {
                status(formStatus, 'This session is no longer eligible for rescheduling.', true);
                return;
            }
            const localValue = timeInput.value;
            const start = new Date(`${localValue}:00+08:00`);
            const previousStart = Date.parse(selectedCard.dataset.sessionStart);
            const previousEnd = Date.parse(selectedCard.dataset.sessionEnd);
            if (!Number.isFinite(start.getTime()) || !Number.isFinite(previousStart) || !Number.isFinite(previousEnd)) {
                status(formStatus, 'Choose a valid new start time.', true);
                return;
            }
            const end = new Date(start.getTime() + previousEnd - previousStart);
            submit.disabled = true;
            status(formStatus, 'Saving schedule…');
            try {
                await api(`/sessions/${encodeURIComponent(selectedCard.dataset.sessionId)}/schedule`, {
                    method: 'PATCH',
                    body: JSON.stringify({
                        scheduledStartUtc: start.toISOString(),
                        scheduledEndUtc: end.toISOString()
                    })
                });
                const items = (await api('/sessions')).items || [];
                renderSessions(items);
                renderHomeSessions(items);
                dialog.close();
                const message = document.querySelector('[data-session-status-message]');
                status(message, 'Session schedule updated.');
                if (message) message.hidden = false;
            } catch (error) {
                status(formStatus, error.message, true);
            } finally {
                submit.disabled = false;
            }
        });
    }

    function renderHomeSessions(items) {
        const section = document.querySelector('.upcoming');
        if (!section) return;
        const rows = items
            .filter(item => !['completed', 'cancelled', 'no_show'].includes(item.session_status))
            .sort((first, second) => new Date(first.scheduled_start_utc) - new Date(second.scheduled_start_utc))
            .slice(0, 3);
        section.querySelectorAll('.session-item, .empty-state').forEach(item => item.remove());
        const empty = document.createElement('p');
        empty.className = 'empty-state';
        empty.dataset.homeSessionEmpty = '';
        empty.hidden = rows.length > 0;
        empty.textContent = rows.length ? '' : 'No upcoming sessions are scheduled.';
        if (rows.length) {
            rows.forEach(item => {
                const row = document.createElement('div');
                row.className = 'session-item';
                const peer = item.peer_name ? ` with ${item.peer_name}` : '';
                row.innerHTML = `<span class="sess-dot" aria-hidden="true"></span><span class="sess-info">${escapeHtml(item.subject)}${escapeHtml(peer)}</span><time class="sess-time">${escapeHtml(formatPhtDate(new Date(item.scheduled_start_utc), { dateStyle: 'medium', timeStyle: 'short' }))} PHT</time>`;
                section.append(row);
            });
        }
        section.append(empty);
    }

    function renderFeedback(items) {
        const list = document.querySelector('[data-feedback-list]');
        if (!list) return;
        list.innerHTML = items.length ? items.map(item => {
            const userVote = item.user_vote_type || (item.voted_by_current_user === true || item.voted_by_current_user === 1 ? 'up' : '');
            const upvotes = Number(item.upvotes || 0);
            const downvotes = Number(item.downvotes || 0);
            const score = upvotes - downvotes;
            return `<article class="feedback-card" data-feedback-id="${escapeHtml(item.id)}" data-category="${escapeHtml(item.category)}"><div class="feedback-vote-controls" role="group" aria-label="Vote for ${escapeHtml(item.title)}"><button class="feedback-vote feedback-vote-up" type="button" data-live-vote="${escapeHtml(item.id)}" data-vote-type="up" aria-pressed="${userVote === 'up'}" aria-label="Upvote ${escapeHtml(item.title)}"><span aria-hidden="true">▲</span></button><strong class="feedback-vote-score" data-vote-score aria-label="Net votes">${escapeHtml(score)}</strong><button class="feedback-vote feedback-vote-down" type="button" data-live-vote="${escapeHtml(item.id)}" data-vote-type="down" aria-pressed="${userVote === 'down'}" aria-label="Downvote ${escapeHtml(item.title)}"><span aria-hidden="true">▼</span></button></div><div class="feedback-card-body"><div class="feedback-card-meta"><span class="tag blue">${escapeHtml(item.category)}</span></div><h3>${escapeHtml(item.title)}</h3><p>${escapeHtml(item.description)}</p><div class="feedback-card-footer">Posted by ${escapeHtml(item.author || 'PALs user')}</div></div></article>`;
        }).join('') : '';
        list.insertAdjacentHTML('beforeend', '<p class="empty-state" data-feedback-empty hidden>No feedback posts yet.</p>');
        const count = document.querySelector('[data-feedback-count]');
        if (count) count.textContent = String(items.length);
        const filter = document.querySelector('[data-feedback-filter]');
        if (filter && !filter.dataset.liveFilterBound) {
            filter.dataset.liveFilterBound = 'true';
            filter.addEventListener('change', () => {
                const visible = [...list.querySelectorAll('.feedback-card')].filter(card => {
                    const matches = filter.value === 'all' || card.dataset.category === filter.value;
                    card.hidden = !matches;
                    return matches;
                });
                const empty = list.querySelector('[data-feedback-empty]');
                if (empty) {
                    empty.textContent = items.length ? 'No feedback posts in this category.' : 'No feedback posts yet.';
                    empty.hidden = visible.length > 0;
                }
            });
        }
        document.querySelector('[data-feedback-filter]')?.dispatchEvent(new Event('change'));
    }

    function renderSessionAnalytics(items) {
        const now = Date.now();
        const counts = { upcoming: 0, requested: 0, completed: 0, cancelled: 0, no_show: 0, past: 0 };
        const subjects = new Map();

        items.forEach(item => {
            const sessionStatus = String(item.session_status || '');
            const startTime = Date.parse(item.scheduled_start_utc);
            if (sessionStatus === 'requested') counts.requested += 1;
            else if (sessionStatus === 'confirmed' && Number.isFinite(startTime) && startTime >= now) counts.upcoming += 1;
            else if (sessionStatus === 'confirmed' && Number.isFinite(startTime)) counts.past += 1;
            else if (sessionStatus === 'completed') counts.completed += 1;
            else if (sessionStatus === 'cancelled') counts.cancelled += 1;
            else if (sessionStatus === 'no_show') counts.no_show += 1;

            const subject = String(item.subject || 'Other');
            subjects.set(subject, (subjects.get(subject) || 0) + 1);
        });

        const total = items.length;
        const stats = {
            total,
            upcoming: counts.upcoming,
            completed: counts.completed,
            requested: counts.requested
        };
        Object.entries(stats).forEach(([key, value]) => {
            const node = document.querySelector(`[data-analytics-stat="${key}"]`);
            if (node) node.textContent = String(value);
        });

        Object.entries(counts).forEach(([key, value]) => {
            const row = document.querySelector(`[data-analytics-row="${key}"]`);
            if (!row) return;
            const count = row.querySelector('[data-analytics-count]');
            const bar = row.querySelector('[data-analytics-bar]');
            if (count) count.textContent = String(value);
            if (bar) bar.style.width = `${total ? Math.round((value / total) * 100) : 0}%`;
        });

        const subjectList = document.querySelector('[data-analytics-subjects]');
        const empty = document.querySelector('[data-analytics-empty]');
        const subjectRows = [...subjects.entries()]
            .sort(([firstName, firstCount], [secondName, secondCount]) =>
                secondCount - firstCount || firstName.localeCompare(secondName));
        if (subjectList) {
            subjectList.innerHTML = subjectRows.map(([subject, count]) =>
                `<div class="analytics-subject-row"><span>${escapeHtml(subject)}</span><strong>${count}</strong></div>`
            ).join('');
        }
        if (empty) empty.hidden = subjectRows.length > 0;

        const updated = document.querySelector('[data-analytics-updated]');
        if (updated) updated.textContent = `Updated ${new Date().toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}`;
    }

    async function renderAnalytics() {
        try {
            const sessions = await api('/sessions');
            renderSessionAnalytics(sessions.items || []);
            status(document.querySelector('[data-analytics-error]'), '');
        } catch (error) {
            status(document.querySelector('[data-analytics-error]'), `Session summary could not be loaded: ${error.message}`, true);
        }

        const [consent, summary] = await Promise.all([
            api('/analytics/consent'),
            api('/analytics/summary')
        ]);
        const consented = consent.consented === true;
        const items = consented ? summary.items || [] : [];
        const button = document.querySelector('[data-analytics-consent-button]');
        if (button) {
            button.disabled = false;
            button.dataset.consented = String(consented);
            button.textContent = consented ? 'Withdraw consent' : 'Allow analytics';
        }
        status(
            document.querySelector('[data-analytics-consent-status]'),
            consented
                ? 'Analytics is enabled. You can withdraw consent at any time.'
                : 'Analytics is off. No activity is recorded until you opt in.'
        );
        const totalEvents = items.reduce((total, item) => total + Number(item.events || 0), 0);
        const totalSeconds = items.reduce((total, item) => total + Number(item.duration_seconds || 0), 0);
        const values = {
            '[data-analytics-feature-count]': items.length,
            '[data-analytics-event-count]': totalEvents,
            '[data-analytics-duration]': `${Math.floor(totalSeconds / 60)} min`
        };
        Object.entries(values).forEach(([selector, value]) => {
            const node = document.querySelector(selector);
            if (node) node.textContent = String(value);
        });
        const host = document.querySelector('[data-analytics-summary]');
        if (!host) return;
        host.innerHTML = !consented
            ? '<p class="empty-state">Enable optional analytics consent to view your activity summary.</p>'
            : items.length
                ? `<div class="table-wrap"><table class="analytics-table"><thead><tr><th scope="col">Feature</th><th scope="col">Event</th><th scope="col">Count</th><th scope="col">Time</th></tr></thead><tbody>${items.map(item => `<tr><td>${escapeHtml(item.feature_key)}</td><td>${escapeHtml(item.event_type)}</td><td>${escapeHtml(item.events)}</td><td>${escapeHtml(item.duration_seconds || 0)} sec</td></tr>`).join('')}</tbody></table></div>`
                : '<p class="empty-state">No consented activity has been recorded yet.</p>';
    }

    function renderResources(items) {
        const page = document.querySelector('[data-resources-page]');
        const tableBody = page?.querySelector('[data-resource-rows]');
        if (!page || !tableBody) return;
        const search = page.querySelector('[data-resource-search]');
        const filterControl = page.querySelector('[data-resource-filter]');
        const results = page.querySelector('[data-resource-results]');
        const errorMessage = page.querySelector('[data-resource-error]');
        const isOwner = item => currentAccount?.id != null
            && String(item.owner_user_id) === String(currentAccount.id);
        const ownedItems = items.filter(isOwner);
        const counts = {
            community: items.filter(item =>
                item.visibility === 'community'
                && item.status === 'active'
                && item.moderation_status === 'visible').length,
            owned: ownedItems.length,
            pending: ownedItems.filter(item => item.moderation_status === 'pending').length,
            archived: ownedItems.filter(item => item.status === 'archived').length,
        };
        Object.entries(counts).forEach(([key, count]) => {
            const target = page.querySelector(`[data-resource-count="${key}"]`);
            if (target) target.textContent = count.toLocaleString();
        });

        const selectedItems = () => {
            const query = search?.value.trim().toLocaleLowerCase() || '';
            const filter = filterControl?.value || 'all';
            return items.filter(item => {
                const owned = isOwner(item);
                const matchesFilter = filter === 'all'
                    || (filter === 'community'
                        && item.visibility === 'community'
                        && item.status === 'active'
                        && item.moderation_status === 'visible')
                    || (filter === 'mine' && owned)
                    || (filter === 'pending' && owned && item.moderation_status === 'pending')
                    || (filter === 'archived' && owned && item.status === 'archived');
                const searchable = [
                    item.title,
                    item.description,
                    item.resource_type,
                    item.visibility,
                    item.status,
                    item.moderation_status,
                ].filter(value => typeof value === 'string').join(' ').toLocaleLowerCase();
                return matchesFilter && searchable.includes(query);
            });
        };

        const renderRows = () => {
            const filtered = selectedItems();
            tableBody.replaceChildren();
            if (filtered.length === 0) {
                const row = document.createElement('tr');
                const cell = document.createElement('td');
                cell.colSpan = 7;
                cell.className = 'resource-empty-cell';
                cell.textContent = items.length === 0
                    ? 'No resources are available yet. Post one to start your learning shelf.'
                    : 'No resources match this search or filter.';
                row.append(cell);
                tableBody.append(row);
            }

            for (const item of filtered) {
                const owned = isOwner(item);
                const row = document.createElement('tr');
                const resourceCell = document.createElement('td');
                const title = document.createElement('strong');
                const description = document.createElement('span');
                title.className = 'resource-title';
                title.textContent = item.title || 'Untitled resource';
                description.className = 'resource-description';
                description.textContent = item.description || 'No description';
                resourceCell.append(title, description);

                const typeCell = document.createElement('td');
                typeCell.textContent = item.resource_type || 'link';
                const visibilityCell = document.createElement('td');
                const visibility = document.createElement('span');
                visibility.className = 'resource-status-pill';
                visibility.dataset.status = item.visibility === 'community' ? 'community' : 'private';
                visibility.textContent = item.visibility === 'community' ? 'Community' : 'Private';
                visibilityCell.append(visibility);

                const statusCell = document.createElement('td');
                const resourceStatus = document.createElement('span');
                let statusLabel;
                let statusKey;
                if (item.status === 'archived') {
                    statusLabel = 'Archived';
                    statusKey = 'archived';
                } else if (item.moderation_status === 'pending') {
                    statusLabel = 'Awaiting review';
                    statusKey = 'pending';
                } else if (item.moderation_status === 'flagged') {
                    statusLabel = 'Flagged';
                    statusKey = 'flagged';
                } else if (item.moderation_status === 'removed') {
                    statusLabel = 'Removed';
                    statusKey = 'removed';
                } else if (item.visibility === 'community') {
                    statusLabel = 'Published';
                    statusKey = 'visible';
                } else {
                    statusLabel = 'Private';
                    statusKey = 'private';
                }
                resourceStatus.className = 'resource-status-pill';
                resourceStatus.dataset.status = statusKey;
                resourceStatus.textContent = statusLabel;
                statusCell.append(resourceStatus);

                const addedCell = document.createElement('td');
                const addedDate = new Date(item.created_at);
                addedCell.textContent = Number.isNaN(addedDate.getTime())
                    ? '—'
                    : addedDate.toLocaleDateString();

                const sourceCell = document.createElement('td');
                const sourceUrl = safeResourceUrl(item.resource_url);
                if (item.downloadable) {
                    const download = document.createElement('a');
                    download.href = `/api/v1/resources/${encodeURIComponent(item.id)}/file`;
                    download.setAttribute('download', '');
                    download.textContent = 'Download';
                    sourceCell.append(download);
                } else if (sourceUrl) {
                    const link = document.createElement('a');
                    link.href = sourceUrl;
                    link.target = '_blank';
                    link.rel = 'noopener noreferrer';
                    link.textContent = 'Open link';
                    sourceCell.append(link);
                } else {
                    sourceCell.textContent = 'Unavailable';
                }

                const actionsCell = document.createElement('td');
                if (owned) {
                    const actions = document.createElement('details');
                    actions.className = 'resource-actions';
                    const summary = document.createElement('summary');
                    summary.textContent = 'Actions';
                    const menu = document.createElement('div');
                    menu.className = 'resource-action-menu';
                    const addAction = (label, callback) => {
                        const button = document.createElement('button');
                        button.type = 'button';
                        button.textContent = label;
                        button.addEventListener('click', () => {
                            actions.open = false;
                            callback();
                        });
                        menu.append(button);
                    };
                    addAction(item.status === 'archived' ? 'Restore' : 'Archive', async () => {
                        try {
                            await api(`/resources/${encodeURIComponent(item.id)}/status`, {
                                method: 'PATCH',
                                body: JSON.stringify({ status: item.status === 'archived' ? 'active' : 'archived' })
                            });
                            await loadResources();
                        } catch (error) {
                            status(errorMessage, error.message, true);
                            if (errorMessage) errorMessage.hidden = false;
                        }
                    });
                    addAction('Edit', () => openResourceEditor(item));
                    addAction('Delete', () => openResourceDelete(item));
                    actions.append(summary, menu);
                    actionsCell.append(actions);
                } else {
                    actionsCell.textContent = '—';
                }

                row.append(resourceCell, typeCell, visibilityCell, statusCell, addedCell, sourceCell, actionsCell);
                tableBody.append(row);
            }

            if (results) results.textContent = `Showing ${filtered.length} of ${items.length} resources`;
            if (errorMessage) errorMessage.hidden = true;
        };

        if (search) search.oninput = renderRows;
        if (filterControl) filterControl.onchange = renderRows;
        renderRows();
    }

    async function loadResources() {
        const page = document.querySelector('[data-resources-page]');
        const tableBody = page?.querySelector('[data-resource-rows]');
        const results = page?.querySelector('[data-resource-results]');
        const errorMessage = page?.querySelector('[data-resource-error]');
        const refresh = document.querySelector('[data-resource-refresh]');
        if (!page || !tableBody) return;

        if (refresh) refresh.disabled = true;
        if (errorMessage) errorMessage.hidden = true;
        if (results) status(results, 'Loading resources…');
        try {
            const response = await api('/resources');
            if (!Array.isArray(response.items)) throw new Error('The resource response was invalid.');
            renderResources(response.items);
        } catch (error) {
            const row = document.createElement('tr');
            const cell = document.createElement('td');
            cell.colSpan = 7;
            cell.className = 'resource-empty-cell';
            cell.textContent = 'The resource library is temporarily unavailable.';
            row.append(cell);
            tableBody.replaceChildren(row);
            status(results, 'Resources could not be loaded.', true);
            if (errorMessage) {
                errorMessage.textContent = `Unable to load resources: ${error.message}`;
                errorMessage.hidden = false;
            }
            console.error('Unable to load resources:', error);
        } finally {
            if (refresh) refresh.disabled = false;
        }
    }

    function openResourceEditor(resource = null) {
        const dialog = document.querySelector('[data-resource-dialog]');
        const form = dialog?.querySelector('[data-resource-form]');
        if (!dialog || !form) return;
        form.reset();
        form.elements.resourceId.value = resource?.id || '';
        form.elements.owner.value = currentAccount?.display_name || currentAccount?.displayName || currentAccount?.email || '';
        form.elements.title.value = resource?.title || '';
        form.elements.description.value = resource?.description || '';
        form.elements.resourceUrl.value = resource?.resource_url || '';
        form.elements.resourceType.value = resource?.resource_type || 'auto';
        form.elements.visibility.value = resource?.visibility === 'community' ? 'public' : resource?.visibility || 'private';
        form.elements.status.value = resource?.status || 'active';
        dialog.querySelector('[data-resource-dialog-title]').textContent = resource ? 'Edit resource' : 'Add resource';
        dialog.querySelector('[data-resource-save]').textContent = resource ? 'Save changes' : 'Post & save';
        dialog.querySelector('[data-resource-file-field]').hidden = Boolean(resource);
        dialog.querySelector('[data-resource-url-field]').hidden = Boolean(resource?.downloadable);
        status(form.querySelector('[data-resource-status]'), '');
        dialog.showModal();
        form.elements.title.focus();
    }

    function openResourceDelete(resource) {
        const dialog = document.querySelector('[data-resource-delete-dialog]');
        const form = dialog?.querySelector('[data-resource-delete-form]');
        if (!dialog || !form) return;
        form.reset();
        form.dataset.resourceId = String(resource.id);
        dialog.querySelector('[data-resource-delete-instruction]').textContent =
            `This permanently removes “${resource.title}” and its uploaded file, if any.`;
        status(form.querySelector('[data-resource-delete-status]'), '');
        dialog.showModal();
        form.elements.confirmationName.focus();
    }

    function renderSettings(consent) {
        const button = document.querySelector('[data-settings-consent]');
        const consented = consent.consented === true;
        if (button) {
            button.disabled = false;
            button.dataset.consented = String(consented);
            button.textContent = consented ? 'Withdraw analytics consent' : 'Allow analytics';
        }
        status(
            document.querySelector('[data-settings-status]'),
            consented
                ? 'Analytics is enabled. You can withdraw consent at any time.'
                : 'Analytics is off. No activity is recorded until you opt in.'
        );
    }

    function initializePasswordChange() {
        const dialog = document.querySelector('[data-password-change-dialog]');
        const form = dialog?.querySelector('[data-password-change-form]');
        const formStatus = dialog?.querySelector('[data-password-change-status]');
        const submit = dialog?.querySelector('[data-password-change-submit]');
        if (!dialog || !form || !formStatus || !submit) return;
        document.querySelector('[data-password-change-open]')?.addEventListener('click', () => {
            form.reset();
            status(formStatus, '');
            dialog.showModal();
            form.elements.currentPassword.focus();
        });
        dialog.querySelectorAll('[data-password-change-close], [data-password-change-cancel]').forEach(button => {
            button.addEventListener('click', () => dialog.close());
        });
        form.addEventListener('submit', async event => {
            event.preventDefault();
            const currentPassword = form.elements.currentPassword.value;
            const newPassword = form.elements.newPassword.value;
            const confirmPassword = form.elements.confirmPassword.value;
            if (newPassword !== confirmPassword) {
                status(formStatus, 'The new passwords do not match.', true);
                form.elements.confirmPassword.focus();
                return;
            }
            submit.disabled = true;
            status(formStatus, 'Updating password…');
            try {
                await api('/account/password', {
                    method: 'POST',
                    body: JSON.stringify({ currentPassword, newPassword })
                });
                form.reset();
                dialog.close();
                status(document.querySelector('[data-settings-status]'), 'Your password has been updated.');
            } catch (error) {
                status(formStatus, error.message, true);
            } finally {
                submit.disabled = false;
            }
        });
    }

    async function initializeSupportChat() {
        const page = document.querySelector('[data-support-chat]');
        if (!page || page.dataset.initialized === 'true') return;
        page.dataset.initialized = 'true';

        const modalHost = document.querySelector('[data-create-ticket-modal-host]');
        const openButton = document.querySelector('[data-create-ticket-open]');
        const pageStatus = page.querySelector('[data-support-chat-status]');
        if (!modalHost || !openButton) return;

        try {
            const response = await fetch('/components/create-ticket/modal.ticket.html', { cache: 'no-store' });
            if (!response.ok) throw new Error(`Ticket form could not be loaded (${response.status}).`);
            modalHost.innerHTML = await response.text();
        } catch (error) {
            openButton.disabled = true;
            status(pageStatus, 'The ticket form is unavailable. Please reload the Help page and try again.', true);
            console.error('Unable to load the support ticket form:', error);
            return;
        }

        bindDialogBackdropDismiss(modalHost);
        const dialog = modalHost.querySelector('[data-ticket-dialog]');
        const createForm = modalHost.querySelector('[data-ticket-create-form]');
        const assignee = modalHost.querySelector('[data-ticket-assignee]');
        const createStatus = modalHost.querySelector('[data-ticket-create-status]');
        const createButton = modalHost.querySelector('[data-ticket-create-submit]');
        const ticketList = page.querySelector('[data-student-ticket-list]');
        const emptyThread = page.querySelector('[data-student-ticket-empty]');
        const activeThread = page.querySelector('[data-student-ticket-thread]');
        const threadTitle = page.querySelector('[data-student-ticket-subject]');
        const threadMeta = page.querySelector('[data-student-ticket-meta]');
        const threadStatus = page.querySelector('[data-student-ticket-status]');
        const messages = page.querySelector('[data-student-ticket-messages]');
        const waitingHint = page.querySelector('[data-ticket-waiting-hint]');
        const replyForm = page.querySelector('[data-student-ticket-reply]');
        const replyStatus = page.querySelector('[data-student-ticket-reply-status]');
        const replyButton = page.querySelector('[data-student-ticket-send]');
        if (!dialog || !createForm || !assignee || !ticketList || !activeThread || !messages || !replyForm) {
            status(pageStatus, 'The support conversation view is incomplete. Please reload the Help page.', true);
            return;
        }

        let tickets = [];
        let selectedTicketId = null;
        let requestPending = false;
        let ticketThreadRequest = 0;

        const roleLabel = role => role === 'tutor' ? 'Teacher' : role ? 'Administrator' : 'PALs support';
        const formatMessageTime = value => {
            const date = new Date(value);
            return Number.isNaN(date.getTime())
                ? 'Just now'
                : new Intl.DateTimeFormat(undefined, {
                    timeZone: 'Asia/Manila',
                    month: 'short',
                    day: 'numeric',
                    hour: 'numeric',
                    minute: '2-digit'
                }).format(date);
        };
        const setMessageFeed = items => {
            const wasAtBottom = messages.childElementCount === 0
                || messages.scrollHeight - messages.scrollTop - messages.clientHeight < 56;
            messages.replaceChildren(...items.map(item => {
                const article = document.createElement('article');
                article.className = `support-chat-message${item.isSupportStaff ? ' is-staff' : ' is-requester'}`;
                const heading = document.createElement('div');
                heading.className = 'support-chat-message-heading';
                const author = document.createElement('strong');
                author.textContent = item.senderName || 'PALs member';
                const role = document.createElement('span');
                role.textContent = roleLabel(item.senderRole);
                const time = document.createElement('time');
                time.textContent = formatMessageTime(item.sentAt);
                heading.append(author, role, time);
                const body = document.createElement('div');
                body.className = 'chat-markdown';
                PalsMarkdown.append(body, item.messageBody || '');
                article.append(heading, body);
                return article;
            }));
            if (wasAtBottom) messages.scrollTop = messages.scrollHeight;
        };

        const renderTicketList = () => {
            if (!tickets.length) {
                const empty = document.createElement('p');
                empty.className = 'support-chat-empty';
                empty.textContent = 'No tickets yet. Create one and PALs staff will reply here.';
                ticketList.replaceChildren(empty);
                return;
            }
            ticketList.replaceChildren(...tickets.map(ticket => {
                const button = document.createElement('button');
                button.type = 'button';
                button.className = 'support-ticket-list-item';
                button.setAttribute('aria-current', String(ticket.id === selectedTicketId));
                const title = document.createElement('strong');
                title.textContent = ticket.subject || 'Support request';
                const preview = document.createElement('span');
                preview.textContent = ticket.lastMessage || 'No messages yet.';
                const detail = document.createElement('small');
                detail.textContent = `${String(ticket.ticketStatus || 'open').replaceAll('_', ' ')} · ${formatMessageTime(ticket.updatedAt)}`;
                button.append(title, preview, detail);
                button.addEventListener('click', () => void loadTicketThread(ticket.id));
                return button;
            }));
        };

        const loadTicketThread = async ticketId => {
            const requestedTicketId = Number(ticketId);
            selectedTicketId = requestedTicketId;
            const requestId = ++ticketThreadRequest;
            renderTicketList();
            try {
                const result = await api(`/support/tickets/${requestedTicketId}`);
                if (requestId !== ticketThreadRequest || requestedTicketId !== selectedTicketId) return;
                if (!result.ticket || !Array.isArray(result.messages))
                    throw new Error('The support conversation response was invalid.');
                const ticket = result.ticket;
                const assignedName = ticket.assignedStaffName || 'PALs support';
                threadTitle.textContent = ticket.subject || 'Support request';
                threadMeta.textContent = `Assigned to ${assignedName} (${roleLabel(ticket.assignedStaffRole)})`;
                threadStatus.textContent = String(ticket.ticketStatus || 'open').replaceAll('_', ' ');
                threadStatus.dataset.status = ticket.ticketStatus || 'open';
                setMessageFeed(result.messages);
                const staffHasReplied = result.messages.some(message => message.isSupportStaff === true);
                waitingHint.hidden = staffHasReplied;
                waitingHint.textContent = `Wait for a short minute while you wait for ${assignedName} (${roleLabel(ticket.assignedStaffRole)}) to reply.`;
                const isClosed = ticket.ticketStatus === 'resolved' || ticket.ticketStatus === 'closed';
                replyForm.elements.message.disabled = isClosed;
                replyButton.disabled = isClosed;
                if (isClosed) status(replyStatus, 'This ticket is closed.');
                else status(replyStatus, '');
                emptyThread.hidden = true;
                activeThread.hidden = false;
                status(pageStatus, '');
            } catch (error) {
                if (requestId !== ticketThreadRequest || requestedTicketId !== selectedTicketId) return;
                selectedTicketId = null;
                renderTicketList();
                activeThread.hidden = true;
                emptyThread.hidden = false;
                status(pageStatus, `The support conversation could not be loaded: ${error.message}`, true);
                console.error('Unable to load the support conversation:', error);
            }
        };

        const loadTickets = async preferredTicketId => {
            if (requestPending) return;
            requestPending = true;
            try {
                const result = await api('/support/tickets');
                if (!Array.isArray(result.items))
                    throw new Error('The support ticket list response was invalid.');
                tickets = result.items;
                const selected = tickets.find(ticket => ticket.id === Number(preferredTicketId))
                    || tickets.find(ticket => ticket.id === selectedTicketId)
                    || tickets[0];
                selectedTicketId = selected?.id ?? null;
                renderTicketList();
                if (selected) await loadTicketThread(selected.id);
                else {
                    ticketThreadRequest++;
                    activeThread.hidden = true;
                    emptyThread.hidden = false;
                }
                status(pageStatus, '');
            } catch (error) {
                const empty = document.createElement('p');
                empty.className = 'support-chat-empty form-status-error';
                empty.textContent = `Your support tickets could not be loaded: ${error.message}`;
                ticketList.replaceChildren(empty);
                status(pageStatus, 'Please try reloading your support conversations.', true);
                console.error('Unable to load support tickets:', error);
            } finally {
                requestPending = false;
            }
        };

        try {
            const roster = await api('/support/agents');
            if (!Array.isArray(roster.items)) throw new Error('The support staff list response was invalid.');
            roster.items.forEach(agent => {
                const option = document.createElement('option');
                option.value = String(agent.id);
                option.textContent = `${agent.displayName} · ${roleLabel(agent.role)}`;
                assignee.append(option);
            });
            if (!roster.items.length) {
                createButton.disabled = true;
                status(createStatus, 'No teachers or administrators are available right now.', true);
            }
        } catch (error) {
            createButton.disabled = true;
            status(createStatus, `The staff list could not be loaded: ${error.message}`, true);
            console.error('Unable to load support staff:', error);
        }

        openButton.addEventListener('click', () => {
            createForm.reset();
            assignee.value = 'random';
            status(createStatus, '');
            dialog.showModal();
            createForm.elements.message.focus();
        });
        modalHost.querySelectorAll('[data-ticket-close]').forEach(button => {
            button.addEventListener('click', () => dialog.close());
        });
        createForm.addEventListener('submit', async event => {
            event.preventDefault();
            const message = createForm.elements.message.value.trim();
            if (!message) {
                status(createStatus, 'Write a short report before creating the ticket.', true);
                createForm.elements.message.focus();
                return;
            }
            createButton.disabled = true;
            status(createStatus, 'Creating your ticket…');
            try {
                const result = await api('/support', {
                    method: 'POST',
                    body: JSON.stringify({
                        category: 'Student support',
                        subject: 'Student support request',
                        message,
                        assignedStaffUserId: assignee.value === 'random' ? null : Number(assignee.value)
                    })
                });
                dialog.close();
                createForm.reset();
                status(pageStatus, `Ticket created. ${result.assignedStaff?.displayName || 'PALs staff'} will be with you soon.`);
                await loadTickets(result.ticketId);
            } catch (error) {
                status(createStatus, error.message || 'The ticket could not be created.', true);
            } finally {
                createButton.disabled = assignee.options.length <= 1;
            }
        });
        replyForm.addEventListener('submit', async event => {
            event.preventDefault();
            const message = replyForm.elements.message.value.trim();
            if (!message || !selectedTicketId) return;
            replyButton.disabled = true;
            status(replyStatus, 'Sending…');
            try {
                await api(`/support/tickets/${selectedTicketId}/messages`, {
                    method: 'POST',
                    body: JSON.stringify({ message })
                });
                replyForm.reset();
                await loadTickets(selectedTicketId);
                status(replyStatus, 'Reply sent.');
            } catch (error) {
                status(replyStatus, error.message || 'Your reply could not be sent.', true);
            } finally {
                replyButton.disabled = false;
            }
        });
        replyForm.elements.message.addEventListener('keydown', event => {
            if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return;
            event.preventDefault();
            replyForm.requestSubmit();
        });
        await loadTickets();

        const refreshTimer = window.setInterval(() => {
            if (!document.body.contains(page)) {
                window.clearInterval(refreshTimer);
                return;
            }
            void loadTickets(selectedTicketId);
        }, 10000);
    }

    async function hydratePage(pageUrl) {
        try {
            const account = await hydrateAccount();
            if (account && account.profile_complete !== true && account.profileComplete !== true)
                return;
            if (canCreateLearningRequests(account)) startSessionStatusPolling();
            if (pageUrl === 'help') await initializeSupportChat();
            if (pageUrl === 'home') {
                const [dashboard, recommendations, sessions] = await Promise.all([
                    api('/dashboard'),
                    api('/connect/recommendations?direction=tutors'),
                    api('/sessions')
                ]);
                const values = {
                    sessions: dashboard.sessions_this_month,
                    hours: Number(dashboard.hours_logged || 0).toFixed(1),
                    tutors: dashboard.tutor_connections,
                    requests: dashboard.open_requests
                };
                Object.entries(values).forEach(([key, value]) => { const node = document.querySelector(`[data-home-stat="${key}"]`); if (node) node.textContent = value ?? 0; });
                renderHomeTutors(recommendations.items || []);
                renderHomeSessions(sessions.items || []);
            }
            if (pageUrl === 'tutors') {
                const requestsSection = document.querySelector('[data-my-learning-requests]');
                const canRequest = canCreateLearningRequests(account);
                if (requestsSection) requestsSection.hidden = !canRequest;
                const countLabel = document.querySelector('.tutor-intro-stat span');
                if (countLabel) countLabel.textContent = 'matched tutors';
                const recommendations = await api('/connect/recommendations?direction=tutors');
                renderTutorCards(recommendations.items || []);
                if (canRequest) {
                    try {
                        const requests = await api('/learning-requests');
                        renderMyLearningRequests(requests.items || []);
                        const error = requestsSection?.querySelector('[data-my-learning-requests-error]');
                        if (error) {
                            error.textContent = '';
                            error.hidden = true;
                        }
                    } catch (error) {
                        const message = requestsSection?.querySelector('[data-my-learning-requests-error]');
                        if (message) {
                            message.textContent = `Your learning requests could not be loaded: ${error.message}`;
                            message.hidden = false;
                        }
                    }
                }
            }
            if (pageUrl === 'tutees') {
                renderTutees((await api('/tutees')).items || []);
            }
            if (pageUrl === 'sessions') renderSessions((await api('/sessions')).items || []);
            if (pageUrl === 'feedback') renderFeedback((await api('/feedback')).items || []);
            if (pageUrl === 'resources') {
                await initializeResourcesPage();
            }

            async function initializeResourcesPage() {
                const page = document.querySelector('[data-resources-page]');
                if (!page) return;
                const dialog = page.querySelector('[data-resource-dialog]');
                const form = dialog?.querySelector('[data-resource-form]');
                const deleteDialog = page.querySelector('[data-resource-delete-dialog]');
                document.querySelectorAll('[data-resource-add]').forEach(button => {
                    button.addEventListener('click', () => openResourceEditor());
                });
                document.querySelector('[data-resource-refresh]')?.addEventListener('click', () => {
                    void loadResources();
                });
                dialog?.querySelectorAll('[data-resource-dialog-close], [data-resource-dialog-cancel]').forEach(button => {
                    button.addEventListener('click', () => dialog.close());
                });
                deleteDialog?.querySelector('[data-resource-delete-cancel]')?.addEventListener('click', () => deleteDialog.close());
                form?.addEventListener('submit', event => {
                    event.preventDefault();
                });
                await loadResources();
            }
            if (pageUrl === 'analytics') await renderAnalytics();
            if (pageUrl === 'settings') {
                initializePasswordChange();
                renderSettings(await api('/analytics/consent'));
            }
        } catch (error) {
            const target = document.querySelector('.content');
            if (target) status(target.querySelector('.form-status'), error.message, true);
            if (pageUrl === 'home') status(document.querySelector('[data-home-empty]'), 'Tutor recommendations are unavailable right now.', true);
            if (pageUrl === 'analytics') status(document.querySelector('[data-analytics-consent-status]'), error.message, true);
            if (pageUrl === 'settings') status(document.querySelector('[data-settings-status]'), error.message, true);
            if (pageUrl === 'resources') {
                status(document.querySelector('[data-resource-results]'), 'Resources could not be loaded. Please try again later.', true);
                const errorMessage = document.querySelector('[data-resource-error]');
                if (errorMessage) {
                    errorMessage.textContent = 'The resource library is temporarily unavailable. Please try again later.';
                    errorMessage.hidden = false;
                }
            }
            if (pageUrl === 'feedback') status(document.querySelector('[data-feedback-empty]'), 'Community feedback is unavailable right now.', true);
            if (pageUrl === 'sessions') {
                const list = document.querySelector('[data-session-list]');
                if (list) list.innerHTML = '<p class="empty-state">Live sessions are unavailable right now.</p>';
            }
            if (pageUrl === 'tutors') {
                const list = document.querySelector('[data-tutor-list]');
                if (list) list.innerHTML = '';
                status(document.querySelector('[data-tutor-empty]'), error.message || 'Live recommendations are unavailable right now.', true);
            }
            if (pageUrl === 'tutees') {
                const list = document.querySelector('[data-tutee-list]');
                if (list) list.innerHTML = '';
                status(document.querySelector('[data-tutee-empty]'), error.message || 'Live recommendations are unavailable right now.', true);
            }
            console.error('Live page hydration failed:', error);
        }
    }

    document.addEventListener('submit', async event => {
        const form = event.target;
        if (form.matches('[data-profile-onboarding]')) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const data = new FormData(form);
            const subjects = [...form.querySelectorAll('[name="subjects"]:checked')].map(input => input.value);
            const submit = form.querySelector('[data-profile-onboarding-submit]');
            const formStatus = form.querySelector('[data-profile-onboarding-status]');
            if (subjects.length === 0) {
                status(formStatus, 'Choose at least one learning interest.', true);
                return;
            }
            submit.disabled = true;
            status(formStatus, 'Saving your learning profile…');
            try {
                await api('/me', {
                    method: 'PATCH',
                    body: JSON.stringify({
                        firstName: data.get('firstName'),
                        middleInitial: data.get('middleInitial'),
                        lastName: data.get('lastName'),
                        grade: data.get('grade'),
                        section: data.get('section'),
                        bio: data.get('bio'),
                        subjects
                    })
                });
                status(formStatus, 'Profile saved.');
                const pageUrl = document.querySelector('.nav-item.active')?.dataset.page || 'home';
                await hydratePage(pageUrl);
            } catch (error) {
                status(formStatus, error.message, true);
            } finally {
                submit.disabled = false;
            }
            return;
        }
        if (form.matches('[data-profile-form]')) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const data = new FormData(form);
            try {
                await api('/me', { method: 'PATCH', body: JSON.stringify({
                    firstName: data.get('firstName'),
                    middleInitial: data.get('middleInitial'),
                    lastName: data.get('lastName'),
                    grade: data.get('grade'),
                    section: data.get('section'),
                    bio: data.get('bio'),
                    subjects: [...form.querySelectorAll('[name="subjects"]:checked')].map(input => input.value)
                }) });
                status(form.querySelector('[data-profile-status]'), 'Profile saved.');
                await hydrateAccount();
            } catch (error) { status(form.querySelector('[data-profile-status]'), error.message, true); }
        }
        if (form.matches('#supportForm')) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const data = new FormData(form);
            try {
                await api('/support', { method: 'POST', body: JSON.stringify({ category: data.get('topic'), subject: 'PALs support request', message: data.get('message') }) });
                status(form.querySelector('#formStatus'), 'Support request submitted.');
                form.reset();
            } catch (error) { status(form.querySelector('#formStatus'), error.message, true); }
        }
        if (form.matches('[data-resource-form]')) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const data = new FormData(form);
            const resourceId = String(data.get('resourceId') || '');
            const title = String(data.get('title') || '').trim();
            const resourceUrl = String(data.get('resourceUrl') || '').trim();
            const file = data.get('file');
            const save = form.querySelector('[data-resource-save]');
            const resourceStatus = form.querySelector('[data-resource-status]');
            if (!/^[\p{L}\p{N} #_-]+$/u.test(title)) {
                status(resourceStatus, 'Use letters, numbers, spaces, #, dashes, or underscores in the resource name.', true);
                return;
            }
            if (!resourceId && !(file instanceof File && file.size > 0) && !resourceUrl) {
                status(resourceStatus, 'Choose a file or provide a resource URL.', true);
                return;
            }
            if (file instanceof File && file.size > 50_000_000) {
                status(resourceStatus, 'Files must be 50 MB or smaller.', true);
                return;
            }

            save.disabled = true;
            status(resourceStatus, 'Saving resource…');
            const metadata = {
                title,
                description: String(data.get('description') || ''),
                resourceType: String(data.get('resourceType') || 'auto'),
                visibility: String(data.get('visibility') || 'private'),
                status: String(data.get('status') || 'active')
            };
            try {
                if (!resourceId && file instanceof File && file.size > 0) {
                    const formData = new FormData();
                    formData.append('File', file);
                    Object.entries(metadata).forEach(([key, value]) => formData.append(key, value));
                    await api('/resources/upload', { method: 'POST', body: formData });
                } else {
                    const body = { ...metadata };
                    if (resourceUrl) body.resourceUrl = resourceUrl;
                    else if (resourceId) body.resourceUrl = null;
                    await api(resourceId ? `/resources/${encodeURIComponent(resourceId)}` : '/resources', {
                        method: resourceId ? 'PATCH' : 'POST',
                        body: JSON.stringify(body)
                    });
                }
                status(resourceStatus, 'Resource saved. New or edited resources are reviewed before public listing.');
                form.reset();
                form.closest('dialog')?.close();
                await loadResources();
            } catch (error) {
                status(resourceStatus, error.message, true);
            } finally {
                save.disabled = false;
            }
        }
        if (form.matches('[data-resource-delete-form]')) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const id = form.dataset.resourceId;
            const submit = form.querySelector('[type="submit"]');
            const deleteStatus = form.querySelector('[data-resource-delete-status]');
            submit.disabled = true;
            status(deleteStatus, 'Deleting resource…');
            try {
                await api(`/resources/${encodeURIComponent(id)}`, {
                    method: 'DELETE',
                    body: JSON.stringify({ confirmationName: form.elements.confirmationName.value })
                });
                form.closest('dialog')?.close();
                await loadResources();
            } catch (error) {
                status(deleteStatus, error.message, true);
            } finally {
                submit.disabled = false;
            }
        }
        if (form.matches('[data-request-form]')) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const data = new FormData(form);
            try {
                const start = new Date(data.get('scheduledStart'));
                const end = new Date(data.get('scheduledEnd'));
                if (!Number.isFinite(start.getTime()) || !Number.isFinite(end.getTime()) || end <= start) {
                    status(form.querySelector('[data-request-status]'), 'Choose a session end time after the start.', true);
                    return;
                }
                await api('/connect', {
                    method: 'POST',
                    body: JSON.stringify({
                        requestId: Number(data.get('requestId')),
                        candidateUserId: Number(data.get('candidateUserId')),
                        scheduledStartUtc: start.toISOString(),
                        scheduledEndUtc: end.toISOString()
                    })
                });
                status(form.querySelector('[data-request-status]'), 'Session request sent. The other student must confirm it.');
                form.querySelector('[data-close-dialog]')?.click();
                const pageUrl = document.querySelector('.nav-item.active')?.dataset.page || 'home';
                await hydratePage(pageUrl);
            } catch (error) { status(form.querySelector('[data-request-status]'), error.message, true); }
        }
        if (form.matches('[data-learning-request-form]')) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const data = new FormData(form);
            const proficiencyValue = data.get('currentProficiency');
            try {
                await api('/learning-requests', {
                    method: 'POST',
                    body: JSON.stringify({
                        subject: data.get('subject'),
                        requestedHelp: data.get('requestedHelp'),
                        currentProficiency: proficiencyValue ? Number(proficiencyValue) : null,
                        preferredFormat: 'one_to_one'
                    })
                });
                status(form.querySelector('[data-learning-request-status]'), 'Learning request posted. Matching recommendations are now being refreshed.');
                form.querySelector('[data-close-dialog]')?.click();
                form.reset();
                const pageUrl = document.querySelector('.nav-item.active')?.dataset.page || 'tutors';
                await hydratePage(pageUrl);
            } catch (error) { status(form.querySelector('[data-learning-request-status]'), error.message, true); }
        }
        if (form.matches('[data-feedback-form]')) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const data = new FormData(form);
            try {
                await api('/feedback', { method: 'POST', body: JSON.stringify({ title: data.get('title'), category: data.get('category'), description: data.get('description') }) });
                status(form.querySelector('[data-feedback-status]'), 'Feedback posted.');
                form.reset();
                window.dispatchEvent(new CustomEvent('pals:page-loaded', { detail: { pageUrl: 'feedback' } }));
            } catch (error) { status(form.querySelector('[data-feedback-status]'), error.message, true); }
        }
    }, true);

    document.addEventListener('click', async event => {
        const target = event.target instanceof Element ? event.target : null;
        if (!target) return;
        const deleteRequestButton = target.closest('[data-delete-learning-request]');
        if (deleteRequestButton) {
            event.preventDefault();
            if (!window.confirm('Delete this open learning request? This cannot be undone.')) return;
            const requestId = Number(deleteRequestButton.dataset.deleteLearningRequest);
            if (!Number.isSafeInteger(requestId) || requestId <= 0) return;
            deleteRequestButton.disabled = true;
            const errorStatus = document.querySelector('[data-my-learning-requests-error]');
            if (errorStatus) {
                errorStatus.textContent = '';
                errorStatus.hidden = true;
            }
            try {
                await api(`/learning-requests/${requestId}`, { method: 'DELETE' });
                await hydratePage('tutors');
            } catch (error) {
                if (errorStatus) {
                    errorStatus.textContent = error.message;
                    errorStatus.hidden = false;
                }
                deleteRequestButton.disabled = false;
            }
            return;
        }

        const logoutButton = target.closest('[data-live-logout]');
        if (logoutButton) {
            event.preventDefault();
            event.stopImmediatePropagation();
            logoutButton.disabled = true;
            logoutButton.setAttribute('aria-busy', 'true');
            try {
                await api('/auth/logout', { method: 'POST' });
                window.location.assign('/');
            } catch (error) {
                logoutButton.disabled = false;
                logoutButton.removeAttribute('aria-busy');
                const message = document.querySelector('[data-logout-status]');
                if (message) {
                    message.textContent = error.message;
                    message.hidden = false;
                }
            }
            return;
        }

        const settingsConsentButton = event.target.closest('[data-settings-consent]');
        if (settingsConsentButton) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const enabled = settingsConsentButton.dataset.consented !== 'true';
            settingsConsentButton.disabled = true;
            try {
                const consent = await api('/analytics/consent', {
                    method: 'POST',
                    body: JSON.stringify({ consented: enabled, consentVersion: 'phase2-v1' })
                });
                renderSettings(consent);
            } catch (error) {
                settingsConsentButton.disabled = false;
                status(document.querySelector('[data-settings-status]'), error.message, true);
            }
            return;
        }

        const connectButton = event.target.closest('[data-live-connect]');
        if (connectButton) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const dialog = document.querySelector('[data-request-dialog]');
            const form = dialog?.querySelector('[data-request-form]');
            if (!dialog || !form) return;
            form.reset();
            form.querySelector('[data-request-id]').value = connectButton.dataset.requestId || '';
            form.querySelector('[data-candidate-user-id]').value = connectButton.dataset.candidateUserId || '';
            form.querySelector('[data-request-subject]').value = connectButton.dataset.subject || '';
            form.querySelector('[data-request-tutor-label]').textContent = connectButton.dataset.candidateName || '';
            const isTutorCandidate = connectButton.dataset.candidateRole === 'tutor';
            const title = dialog.querySelector('h2');
            if (title) title.textContent = isTutorCandidate ? 'Request a tutoring session' : 'Offer peer support';
            const submit = form.querySelector('button[type="submit"]');
            if (submit) submit.textContent = isTutorCandidate ? 'Send session request' : 'Send offer';
            status(form.querySelector('[data-request-status]'), '');
            dialog.showModal();
            return;
        }

        const openLearningRequest = event.target.closest('[data-open-learning-request]');
        if (openLearningRequest) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const dialog = document.querySelector('[data-learning-request-dialog]');
            if (dialog && !dialog.open) dialog.showModal();
            return;
        }

        const consentButton = event.target.closest('[data-analytics-consent-button]');
        if (consentButton) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const enabled = consentButton.dataset.consented !== 'true';
            consentButton.disabled = true;
            try {
                await api('/analytics/consent', {
                    method: 'POST',
                    body: JSON.stringify({ consented: enabled, consentVersion: 'phase2-v1' })
                });
                await renderAnalytics();
                if (enabled) await trackPageView('analytics');
            } catch (error) {
                consentButton.disabled = false;
                status(document.querySelector('[data-analytics-consent-status]'), error.message, true);
            }
            return;
        }

        const sessionAction = event.target.closest('[data-live-session] [data-session-action]');
        if (sessionAction) {
            event.preventDefault();
            event.stopImmediatePropagation();
            const card = sessionAction.closest('[data-live-session]');
            const id = card?.dataset.sessionId;
            const action = sessionAction.dataset.sessionAction;
            if (action === 'respond' && card) {
                const conversationId = Number(card.dataset.conversationId);
                const errorStatus = document.querySelector('[data-session-status-message]');
                if (!Number.isSafeInteger(conversationId) || conversationId <= 0) {
                    status(errorStatus, 'This session request has no chat conversation yet.', true);
                    if (errorStatus) errorStatus.hidden = false;
                    return;
                }
                try {
                    sessionStorage.setItem('pals:openConversationId', String(conversationId));
                } catch (error) {
                    console.error('Unable to open the session request conversation:', error);
                    status(errorStatus, 'The conversation could not be opened. Please go to Messages and select it.', true);
                    if (errorStatus) errorStatus.hidden = false;
                    return;
                }
                document.querySelector('.nav-item[data-page="messages"]')?.click();
                return;
            }
            const nextStatus = action === 'complete' ? 'completed' : action === 'confirm' ? 'confirmed' : 'cancelled';
            if (!id) return;
            sessionAction.disabled = true;
            try {
                await api(`/sessions/${encodeURIComponent(id)}`, { method: 'PATCH', body: JSON.stringify({ status: nextStatus }) });
                const items = (await api('/sessions')).items || [];
                renderSessions(items);
                renderHomeSessions(items);
            } catch (error) {
                const message = document.querySelector('[data-session-status-message]');
                status(message, error.message, true);
                if (message) message.hidden = false;
                sessionAction.disabled = false;
            }
            return;
        }
        const vote = event.target.closest('[data-live-vote][data-vote-type]');
        if (!vote) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        const card = vote.closest('.feedback-card');
        const controls = card?.querySelectorAll('[data-live-vote][data-vote-type]');
        const score = card?.querySelector('[data-vote-score]');
        const voteType = vote.dataset.voteType;
        const currentVote = [...(controls || [])].find(button => button.getAttribute('aria-pressed') === 'true')?.dataset.voteType;
        if (!card || !controls || !score || !['up', 'down'].includes(voteType) || voteType === currentVote) return;
        controls.forEach(button => { button.disabled = true; });
        try {
            const route = voteType === 'down'
                ? `/feedback/${vote.dataset.liveVote}/votes/down`
                : `/feedback/${vote.dataset.liveVote}/votes`;
            await api(route, { method: 'POST', body: '{}' });
            controls.forEach(button => {
                button.setAttribute('aria-pressed', String(button.dataset.voteType === voteType));
                button.disabled = false;
            });
            const previousScore = Number(score.textContent || 0);
            score.textContent = String(previousScore + (voteType === 'up' ? 1 : -1) - (currentVote === 'up' ? 1 : currentVote === 'down' ? -1 : 0));
        } catch (error) {
            controls.forEach(button => { button.disabled = false; });
            status(document.querySelector('[data-feedback-status]'), error.message, true);
        }
    }, true);

    window.addEventListener('pals:page-loaded', event => {
        bindDialogBackdropDismiss(document.querySelector('.content') || document);
        void hydratePage(event.detail.pageUrl);
        void trackPageView(event.detail.pageUrl);
    });
})();
