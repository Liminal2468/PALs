document.addEventListener('DOMContentLoaded', () => {
    const root = document.getElementById('palRoot');
    const toggle = document.getElementById('darkToggle');
    const label = document.getElementById('modeLabel');
    const sidebarToggle = document.getElementById('sidebarToggle');
    const shell = document.querySelector('.shell');
    const content = document.querySelector('.content');
    const navItems = [...document.querySelectorAll('.nav-item')];

    const keys = {
        profile: 'pals:profile',
        settings: 'pals:settings',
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

    function localDateKey(date) {
        const month = String(date.getMonth() + 1).padStart(2, '0');
        const day = String(date.getDate()).padStart(2, '0');
        return `${date.getFullYear()}-${month}-${day}`;
    }

    function dateFromKey(key) {
        const [year, month, day] = key.split('-').map(Number);
        return new Date(year, month - 1, day);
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
        try {
            const response = await fetch(pageUrl);
            if (!response.ok) throw new Error(`Request failed with status ${response.status}.`);
            content.innerHTML = await response.text();
            setActivePage(pageUrl);
            initializeLoadedPage();
            emit('pals:page-loaded', { pageUrl });
        } catch (error) {
            console.error('Failed to load page:', error);
            content.innerHTML = `<div style="padding:20px;color:var(--text-secondary)">
                <h3>Unable to load content</h3>
                <p>Make sure you are running PALs from a local web server, then try again.</p>
            </div>`;
        }
    }

    function initializeLoadedPage() {
        initializeHome();
        initializeTutors();
        initializeTutees();
        initializeSessions();
        initializeHelp();
        initializeFeedback();
        initializeProfile();
        initializeSettings();
        initializeAnalytics();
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

        const today = new Date();
        today.setHours(0, 0, 0, 0);
        list.querySelectorAll('[data-demo-session]').forEach(card => {
            const date = new Date(today);
            date.setDate(date.getDate() + Number(card.dataset.sessionDayOffset || 0));
            card.dataset.sessionDate = localDateKey(date);
            const dayLabel = card.querySelector('[data-session-day-label]');
            if (dayLabel) {
                dayLabel.textContent = date.getTime() === today.getTime()
                    ? 'Today'
                    : date.toLocaleDateString(undefined, { weekday: 'short' });
            }
        });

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
        initializeSessionCalendar();
        updateSessionList();
    }

    function initializeSessionCalendar() {
        const calendar = content.querySelector('[data-session-calendar]');
        if (!calendar) return;

        const monthLabel = calendar.querySelector('[data-calendar-month]');
        const daysGrid = calendar.querySelector('[data-calendar-days]');
        const selectionLabel = calendar.querySelector('[data-calendar-selection]');
        const clearButton = calendar.querySelector('[data-calendar-clear]');
        const now = new Date();
        let displayedMonth = new Date(now.getFullYear(), now.getMonth(), 1);
        let selectedDate = '';

        const renderCalendar = () => {
            const year = displayedMonth.getFullYear();
            const month = displayedMonth.getMonth();
            monthLabel.textContent = displayedMonth.toLocaleDateString(undefined, {
                month: 'long',
                year: 'numeric'
            });
            daysGrid.replaceChildren();

            const firstDayIndex = (new Date(year, month, 1).getDay() + 6) % 7;
            const totalDays = new Date(year, month + 1, 0).getDate();
            const rows = Math.ceil((firstDayIndex + totalDays) / 7);
            daysGrid.style.gridTemplateRows = `repeat(${rows}, minmax(56px, 1fr))`;
            for (let index = 0; index < firstDayIndex; index++) {
                const empty = document.createElement('span');
                empty.className = 'session-calendar-empty';
                empty.setAttribute('aria-hidden', 'true');
                daysGrid.append(empty);
            }

            const eventCounts = new Map();
            content.querySelectorAll('[data-session-card][data-session-date]').forEach(card => {
                const date = card.dataset.sessionDate;
                eventCounts.set(date, (eventCounts.get(date) || 0) + 1);
            });

            const todayKey = localDateKey(now);
            for (let day = 1; day <= totalDays; day++) {
                const date = new Date(year, month, day);
                const dateKey = localDateKey(date);
                const count = eventCounts.get(dateKey) || 0;
                const button = document.createElement('button');
                button.className = 'session-calendar-day';
                button.type = 'button';
                button.dataset.calendarDate = dateKey;
                button.setAttribute('aria-pressed', String(selectedDate === dateKey));
                button.setAttribute('aria-label',
                    `${date.toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })}, ` +
                    `${count} ${count === 1 ? 'session' : 'sessions'}`);
                if (dateKey === todayKey) button.classList.add('is-today');
                if (dateKey === selectedDate) button.classList.add('is-selected');
                if (count > 0) button.classList.add('has-sessions');

                const number = document.createElement('span');
                number.className = 'session-calendar-day-number';
                number.textContent = String(day);
                button.append(number);
                if (count > 0) {
                    const eventCount = document.createElement('span');
                    eventCount.className = 'session-calendar-event-count';
                    eventCount.textContent = `${count} ${count === 1 ? 'session' : 'sessions'}`;
                    button.append(eventCount);
                }

                button.addEventListener('click', () => {
                    selectedDate = dateKey;
                    calendar.dataset.selectedDate = selectedDate;
                    renderCalendar();
                    updateSessionList();
                    daysGrid.querySelector(`[data-calendar-date="${selectedDate}"]`)?.focus();
                });
                daysGrid.append(button);
            }

            const filledCells = firstDayIndex + totalDays;
            for (let index = filledCells; index < rows * 7; index++) {
                const empty = document.createElement('span');
                empty.className = 'session-calendar-empty';
                empty.setAttribute('aria-hidden', 'true');
                daysGrid.append(empty);
            }

            clearButton.disabled = !selectedDate;
            selectionLabel.textContent = selectedDate
                ? `Showing sessions for ${dateFromKey(selectedDate).toLocaleDateString(undefined, {
                    weekday: 'long',
                    month: 'long',
                    day: 'numeric'
                })}.`
                : 'Select a date to filter your schedule.';
        };

        calendar.querySelector('[data-calendar-prev]').addEventListener('click', () => {
            displayedMonth = new Date(displayedMonth.getFullYear(), displayedMonth.getMonth() - 1, 1);
            renderCalendar();
        });
        calendar.querySelector('[data-calendar-next]').addEventListener('click', () => {
            displayedMonth = new Date(displayedMonth.getFullYear(), displayedMonth.getMonth() + 1, 1);
            renderCalendar();
        });
        calendar.querySelector('[data-calendar-today]').addEventListener('click', () => {
            const today = new Date();
            displayedMonth = new Date(today.getFullYear(), today.getMonth(), 1);
            selectedDate = localDateKey(today);
            calendar.dataset.selectedDate = selectedDate;
            renderCalendar();
            updateSessionList();
            daysGrid.querySelector(`[data-calendar-date="${selectedDate}"]`)?.focus();
        });
        clearButton.addEventListener('click', () => {
            selectedDate = '';
            calendar.dataset.selectedDate = '';
            renderCalendar();
            updateSessionList();
        });

        renderCalendar();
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
        if (!Number.isNaN(date.getTime())) card.dataset.sessionDate = localDateKey(date);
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
        const chatButton = document.createElement('button');
        chatButton.className = 'text-button session-message-link';
        chatButton.type = 'button';
        chatButton.dataset.navigate = 'pages/messages.html';
        chatButton.dataset.messageSession = request.id;
        chatButton.textContent = 'Open chat';
        top.append(subject, status);
        title.textContent = titleText;
        main.append(top, title, peer, note, chatButton);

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
        const selectedDate = content.querySelector('[data-session-calendar]')?.dataset.selectedDate || '';
        const counts = { requested: 0, upcoming: 0, completed: 0, cancelled: 0 };
        let visible = 0;
        cards.forEach(card => {
            const status = card.dataset.status;
            if (counts[status] !== undefined) counts[status]++;
            const matchesStatus = filter === 'all' || status === filter;
            const matchesDate = !selectedDate || card.dataset.sessionDate === selectedDate;
            const matches = matchesStatus && matchesDate;
            card.hidden = !matches;
            if (matches) visible++;
        });
        Object.entries(counts).forEach(([status, count]) => {
            const target = content.querySelector(`[data-session-stat="${status}"]`);
            if (target) target.textContent = String(count);
        });
        const empty = content.querySelector('[data-session-empty]');
        if (empty) {
            empty.hidden = visible > 0;
            if (selectedDate) {
                const dateLabel = dateFromKey(selectedDate).toLocaleDateString(undefined, {
                    month: 'long',
                    day: 'numeric'
                });
                empty.textContent = `No sessions match ${dateLabel}. Choose another day or show all dates.`;
            } else {
                empty.textContent = 'No sessions in this view yet. Find a tutor to send a request.';
            }
        }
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
                fetch('FAQs.html'),
                fetch('ContactSupport.html')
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

    function initializeSettings() {
        const form = content.querySelector('[data-settings-form]');
        if (!form) return;
        const status = form.querySelector('[data-settings-status]');
        const fallback = { sessionReminders: false, weeklySummary: false };
        let preferences;
        try {
            preferences = readStored(keys.settings, fallback);
            if (!preferences || typeof preferences !== 'object' || Array.isArray(preferences) ||
                typeof preferences.sessionReminders !== 'boolean' ||
                typeof preferences.weeklySummary !== 'boolean') {
                throw new Error('Saved settings have an invalid format.');
            }
            form.elements.sessionReminders.checked = preferences.sessionReminders;
            form.elements.weeklySummary.checked = preferences.weeklySummary;
        } catch (error) {
            console.error('Unable to load saved settings:', error);
            setFormStatus(status, error.message, true);
            preferences = fallback;
        }

        const savedTheme = localStorage.getItem('theme');
        form.elements.theme.value = ['light', 'dark'].includes(savedTheme) ? savedTheme : 'system';
        form.addEventListener('submit', event => {
            event.preventDefault();
            const updated = {
                sessionReminders: form.elements.sessionReminders.checked,
                weeklySummary: form.elements.weeklySummary.checked
            };
            const theme = form.elements.theme.value;
            try {
                saveStored(keys.settings, updated);
                localStorage.setItem('theme', theme);
                applyTheme(theme);
                setFormStatus(status, 'Preferences saved in this browser.');
            } catch (error) {
                console.error('Unable to save settings:', error);
                setFormStatus(status, 'Preferences could not be saved in browser storage.', true);
            }
        });
    }

    async function initializeAnalytics() {
        const analytics = content.querySelector('[data-analytics-stat="total"]');
        if (!analytics) return;
        const errorMessage = content.querySelector('[data-analytics-error]');
        try {
            const response = await fetch('pages/sessions.html');
            if (!response.ok) throw new Error(`Session data request failed with status ${response.status}.`);
            const markup = await response.text();
            const page = new DOMParser().parseFromString(markup, 'text/html');
            const cards = [...page.querySelectorAll('[data-demo-session][data-session-id]')];
            if (!cards.length) throw new Error('Sample session records are missing.');

            const statuses = readStored(keys.sessionStatuses, {});
            if (!statuses || typeof statuses !== 'object' || Array.isArray(statuses)) {
                throw new Error('Saved session statuses have an invalid format.');
            }
            const counts = { requested: 0, upcoming: 0, completed: 0, cancelled: 0 };
            const subjects = new Map();
            cards.forEach(card => {
                const status = statuses[card.dataset.sessionId] || card.dataset.status;
                if (!Object.prototype.hasOwnProperty.call(counts, status)) {
                    throw new Error('A saved session status has an invalid value.');
                }
                counts[status]++;
                const subject = card.querySelector('.session-card-top .tag')?.textContent.trim();
                if (subject) subjects.set(subject, (subjects.get(subject) || 0) + 1);
            });

            const requests = readStored(keys.requests, []);
            if (!Array.isArray(requests)) throw new Error('Saved session requests have an invalid format.');
            requests.forEach(request => {
                if (!request || typeof request.id !== 'string' || typeof request.subject !== 'string' ||
                    typeof request.status !== 'string') {
                    throw new Error('A saved session request has an invalid format.');
                }
                const status = request.status === 'cancelled' ? 'cancelled' : request.status;
                if (!Object.prototype.hasOwnProperty.call(counts, status)) {
                    throw new Error('A saved session request has an invalid status.');
                }
                counts[status]++;
                const subject = request.subject.trim();
                if (subject) subjects.set(subject, (subjects.get(subject) || 0) + 1);
            });

            const total = Object.values(counts).reduce((sum, count) => sum + count, 0);
            content.querySelector('[data-analytics-stat="total"]').textContent = String(total);
            Object.entries(counts).forEach(([status, count]) => {
                const stat = content.querySelector(`[data-analytics-stat="${status}"]`);
                if (stat) stat.textContent = String(count);
                const row = content.querySelector(`[data-analytics-row="${status}"]`);
                if (row) {
                    row.querySelector('[data-analytics-count]').textContent = String(count);
                    row.querySelector('[data-analytics-bar]').style.width =
                        `${total ? Math.round(count / total * 100) : 0}%`;
                }
            });

            const subjectList = content.querySelector('[data-analytics-subjects]');
            const empty = content.querySelector('[data-analytics-empty]');
            const sortedSubjects = [...subjects.entries()].sort((first, second) =>
                second[1] - first[1] || first[0].localeCompare(second[0]));
            empty.hidden = sortedSubjects.length > 0;
            sortedSubjects.forEach(([subject, count]) => {
                const row = document.createElement('div');
                row.className = 'analytics-subject-row';
                const name = document.createElement('span');
                name.textContent = subject;
                const value = document.createElement('strong');
                value.textContent = String(count);
                row.append(name, value);
                subjectList.append(row);
            });
            content.querySelector('[data-analytics-updated]').textContent =
                `Updated ${new Date().toLocaleDateString(undefined, { month: 'short', day: 'numeric' })}`;
        } catch (error) {
            console.error('Unable to load learning analytics:', error);
            errorMessage.textContent = 'Learning analytics could not be loaded. Please reload this page and try again.';
            errorMessage.hidden = false;
        }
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
            if (nav.dataset.messageSession) {
                sessionStorage.setItem('pals:activeConversation', nav.dataset.messageSession);
            }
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
            status.textContent = 'The support form is not connected to a ticketing or email service yet, so your message has not been sent. Please contact the designated PALs support team through your school’s approved channel.';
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

    const themePreference = localStorage.getItem('theme') || 'system';
    const colorScheme = window.matchMedia('(prefers-color-scheme: dark)');

    function applyTheme(theme) {
        const dark = theme === 'dark' || (theme === 'system' && colorScheme.matches);
        root?.classList.toggle('dark', dark);
        if (toggle) toggle.checked = dark;
        if (label) label.textContent = dark ? 'Dark' : 'Light';
    }

    applyTheme(themePreference);
    colorScheme.addEventListener?.('change', event => {
        if (localStorage.getItem('theme') === 'system') applyTheme(event.matches ? 'dark' : 'light');
    });
    if (toggle) {
        toggle.addEventListener('change', () => {
            const theme = toggle.checked ? 'dark' : 'light';
            applyTheme(theme);
            localStorage.setItem('theme', theme);
        });
    }

    if (window.matchMedia('(max-width: 768px)').matches) shell?.classList.add('collapsed');
    sidebarToggle?.addEventListener('click', () => shell?.classList.toggle('collapsed'));

    try {
        const profile = readStored(keys.profile, null);
        if (profile) {
            updateHeader({
                displayName: typeof profile.displayName === 'string' ? profile.displayName : 'J. Mike',
                grade: typeof profile.grade === 'string' ? profile.grade : 'Grade 12',
                section: typeof profile.section === 'string' ? profile.section : 'ITM302'
            });
        }
    } catch (error) {
        console.error('Unable to load the saved profile for the header:', error);
    }
    loadPage('pages/home.html');
});
