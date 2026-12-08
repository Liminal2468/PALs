(() => {
    const messageStorageKey = 'pals:sessionMessages:v1';
    const requestStorageKey = 'pals:sessionRequests';
    const activeConversationKey = 'pals:activeConversation';
    const maximumMessageLength = 2000;

    function minutesAgo(minutes) {
        return new Date(Date.now() - minutes * 60_000).toISOString();
    }

    function initials(name) {
        return name.trim().split(/\s+/).slice(0, 2).map(part => part[0] || '').join('').toUpperCase() || 'P';
    }

    function buildDemoSessions() {
        const sessionDate = (dayOffset, hour, minute) => {
            const date = new Date();
            date.setDate(date.getDate() + dayOffset);
            date.setHours(hour, minute, 0, 0);
            return date.toISOString();
        };

        return [
            {
                id: 'demo-session-self-improvement',
                title: 'Self Improvement',
                subject: 'Self Improvement',
                peer: 'Prince Alfred Mosante',
                peerRole: 'Peer tutor',
                sessionStatus: 'Upcoming',
                sessionTime: sessionDate(0, 16, 0),
                messages: [
                    { sender: 'peer', text: 'Hi! Looking forward to our study session. What would you like to focus on?', sentAt: minutesAgo(36) },
                    { sender: 'self', text: 'Could we go over setting a weekly study routine?', sentAt: minutesAgo(28) },
                    { sender: 'peer', text: 'Absolutely. We can make a simple plan together and adjust it to your schedule.', sentAt: minutesAgo(21) }
                ]
            },
            {
                id: 'demo-session-chemistry',
                title: 'Chemistry review',
                subject: 'Chemistry',
                peer: 'Nesabel Nicart',
                peerRole: 'Peer tutor',
                sessionStatus: 'Upcoming',
                sessionTime: sessionDate(1, 14, 30),
                messages: [
                    { sender: 'peer', text: 'I can help review the balancing equations practice before we meet.', sentAt: minutesAgo(190) }
                ]
            },
            {
                id: 'demo-session-mobile-apps',
                title: 'Mobile App Programming 2',
                subject: 'Mobile App Programming 2',
                peer: 'Darniel Prince Joe Egenias',
                peerRole: 'Peer tutor',
                sessionStatus: 'Upcoming',
                sessionTime: sessionDate(7, 15, 0),
                messages: [
                    { sender: 'self', text: 'I have a question about the navigation flow for my app.', sentAt: minutesAgo(1_440) },
                    { sender: 'peer', text: 'Bring the screen flow and we can review it step by step.', sentAt: minutesAgo(1_420) }
                ]
            }
        ];
    }

    function setError(errorElement, message) {
        errorElement.textContent = message;
        errorElement.hidden = !message;
    }

    function setStatus(statusElement, message, isError = false) {
        statusElement.textContent = message;
        statusElement.classList.toggle('form-status-error', isError);
    }

    function readStoredMessages(errorElement) {
        try {
            const raw = localStorage.getItem(messageStorageKey);
            if (raw === null) return { messages: Object.create(null), canPersist: true };

            const parsed = JSON.parse(raw);
            if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
                throw new Error('Saved chat data must be an object indexed by session.');
            }

            const messages = Object.create(null);
            for (const [sessionId, entries] of Object.entries(parsed)) {
                if (!Array.isArray(entries)) throw new Error('A saved conversation has an invalid message list.');
                messages[sessionId] = entries.map(entry => {
                    if (!entry || !['peer', 'self'].includes(entry.sender) ||
                        typeof entry.text !== 'string' || entry.text.length > maximumMessageLength ||
                        typeof entry.sentAt !== 'string' || Number.isNaN(Date.parse(entry.sentAt))) {
                        throw new Error('A saved message has an invalid format.');
                    }
                    return { sender: entry.sender, text: entry.text, sentAt: entry.sentAt };
                });
            }
            return { messages, canPersist: true };
        } catch (error) {
            console.error('Unable to read saved PALs messages:', error);
            setError(errorElement, 'Saved chat data could not be read. Sample conversations are shown; new messages cannot be saved until browser storage is available.');
            return { messages: Object.create(null), canPersist: false };
        }
    }

    function readSessionRequests(errorElement) {
        try {
            const raw = localStorage.getItem(requestStorageKey);
            if (raw === null) return [];
            const requests = JSON.parse(raw);
            if (!Array.isArray(requests)) throw new Error('Saved session requests must be a list.');

            return requests.map(request => {
                if (!request || typeof request.id !== 'string' || !request.id ||
                    typeof request.tutor !== 'string' || !request.tutor ||
                    typeof request.subject !== 'string' || !request.subject ||
                    typeof request.preferredTime !== 'string') {
                    throw new Error('A saved session request has an invalid format.');
                }
                const requestRole = request.role || 'tutor';
                if (!['tutor', 'tutee'].includes(requestRole)) {
                    throw new Error('A saved session request has an invalid role.');
                }

                const date = new Date(request.preferredTime);
                return {
                    id: request.id,
                    title: `${request.subject} ${requestRole === 'tutee' ? 'support offer' : 'tutoring request'}`,
                    subject: request.subject,
                    peer: request.tutor,
                    peerRole: requestRole === 'tutee' ? 'Tutee' : 'Peer tutor',
                    sessionStatus: request.status === 'cancelled' ? 'Cancelled' : 'Pending response',
                    sessionTime: Number.isNaN(date.getTime()) ? '' : date.toISOString(),
                    messages: []
                };
            }).filter(request => request.sessionStatus !== 'Cancelled');
        } catch (error) {
            console.error('Unable to read PALs session requests for chat:', error);
            setError(errorElement, error.message || 'Saved session requests could not be read.');
            return [];
        }
    }

    function formatTime(value) {
        const date = new Date(value);
        if (Number.isNaN(date.getTime())) return '';
        return date.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
    }

    function formatDay(value) {
        const date = new Date(value);
        if (Number.isNaN(date.getTime())) return 'Earlier';
        const today = new Date();
        const yesterday = new Date(today);
        yesterday.setDate(today.getDate() - 1);
        const key = item => `${item.getFullYear()}-${item.getMonth()}-${item.getDate()}`;
        if (key(date) === key(today)) return 'Today';
        if (key(date) === key(yesterday)) return 'Yesterday';
        return date.toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric' });
    }

    function formatSessionTime(value) {
        if (!value) return 'Time not set';
        const date = new Date(value);
        if (Number.isNaN(date.getTime())) return 'Time not set';
        const today = new Date();
        const tomorrow = new Date();
        tomorrow.setDate(today.getDate() + 1);
        const key = item => `${item.getFullYear()}-${item.getMonth()}-${item.getDate()}`;
        const day = key(date) === key(today)
            ? 'Today'
            : key(date) === key(tomorrow)
                ? 'Tomorrow'
                : date.toLocaleDateString(undefined, { weekday: 'short', month: 'short', day: 'numeric' });
        return `${day} · ${formatTime(date)}`;
    }

    function showChatPage() {
        const workspace = document.querySelector('[data-message-workspace]');
        if (!workspace) return;

        const list = workspace.querySelector('[data-message-conversation-list]');
        const search = workspace.querySelector('[data-message-search]');
        const listEmpty = workspace.querySelector('[data-message-list-empty]');
        const count = workspace.querySelector('[data-message-count]');
        const selectionEmpty = workspace.querySelector('[data-message-selection-empty]');
        const thread = workspace.querySelector('[data-message-thread]');
        const messageList = workspace.querySelector('[data-message-list]');
        const peerAvatar = workspace.querySelector('[data-message-peer-avatar]');
        const subjectHeading = workspace.querySelector('[data-message-subject]');
        const peerHeading = workspace.querySelector('[data-message-peer]');
        const sessionTitle = workspace.querySelector('[data-message-session-title]');
        const sessionTime = workspace.querySelector('[data-message-session-time]');
        const form = workspace.querySelector('[data-message-form]');
        const input = form.querySelector('textarea');
        const sendButton = form.querySelector('[data-message-send]');
        const characterCount = form.querySelector('[data-message-character-count]');
        const status = form.querySelector('[data-message-status]');
        const errorElement = document.querySelector('[data-message-error]');

        setError(errorElement, '');
        const { messages: persistedMessages, canPersist } = readStoredMessages(errorElement);
        const conversations = [...readSessionRequests(errorElement), ...buildDemoSessions()];
        const sessionIds = new Set();
        for (const conversation of conversations) {
            if (sessionIds.has(conversation.id)) {
                setError(errorElement, 'Two conversations have the same session ID. Check saved session data.');
                continue;
            }
            sessionIds.add(conversation.id);
            if (Object.hasOwn(persistedMessages, conversation.id)) {
                conversation.messages = persistedMessages[conversation.id];
            }
            conversation.messages.sort((left, right) => Date.parse(left.sentAt) - Date.parse(right.sentAt));
        }

        let selectedId = '';
        try {
            selectedId = sessionStorage.getItem(activeConversationKey) || '';
            sessionStorage.removeItem(activeConversationKey);
        } catch (error) {
            console.error('Unable to read the selected PALs conversation:', error);
            setError(errorElement, 'The selected session could not be restored from this browser tab.');
        }

        const selectedConversation = () => conversations.find(conversation => conversation.id === selectedId);

        function renderConversationList() {
            const query = search.value.trim().toLocaleLowerCase();
            const matches = conversations.filter(conversation =>
                `${conversation.title} ${conversation.subject} ${conversation.peer} ${conversation.peerRole}`
                    .toLocaleLowerCase().includes(query));
            list.replaceChildren();
            listEmpty.hidden = matches.length > 0;
            count.textContent = String(conversations.length);

            for (const conversation of matches) {
                const button = document.createElement('button');
                button.className = 'message-conversation';
                button.type = 'button';
                button.dataset.messageSessionId = conversation.id;
                button.setAttribute('aria-pressed', String(conversation.id === selectedId));
                button.setAttribute('aria-label', `${conversation.title} with ${conversation.peer}, ${conversation.peerRole}`);

                const avatar = document.createElement('span');
                avatar.className = 'message-conversation-avatar';
                avatar.textContent = initials(conversation.peer);
                avatar.setAttribute('aria-hidden', 'true');

                const copy = document.createElement('span');
                copy.className = 'message-conversation-copy';
                const title = document.createElement('strong');
                title.textContent = conversation.title;
                const peer = document.createElement('span');
                peer.className = 'message-conversation-peer';
                peer.textContent = `${conversation.peerRole}: ${conversation.peer}`;
                const preview = document.createElement('span');
                preview.className = 'message-conversation-preview';
                const lastMessage = conversation.messages.at(-1);
                preview.textContent = lastMessage
                    ? `${lastMessage.sender === 'self' ? 'You: ' : ''}${lastMessage.text}`
                    : 'Start the conversation';
                copy.append(title, peer, preview);

                const meta = document.createElement('span');
                meta.className = 'message-conversation-meta';
                const sessionStatus = document.createElement('span');
                sessionStatus.className = 'message-session-status';
                sessionStatus.textContent = conversation.sessionStatus;
                const lastTime = document.createElement('time');
                lastTime.className = 'message-conversation-time';
                if (lastMessage) {
                    lastTime.dateTime = lastMessage.sentAt;
                    lastTime.textContent = formatDay(lastMessage.sentAt) === 'Today'
                        ? formatTime(lastMessage.sentAt)
                        : formatDay(lastMessage.sentAt);
                }
                meta.append(sessionStatus, lastTime);
                button.append(avatar, copy, meta);
                list.append(button);
            }
        }

        function renderMessages(conversation) {
            messageList.replaceChildren();
            if (!conversation.messages.length) {
                const empty = document.createElement('div');
                empty.className = 'message-thread-empty-state';
                const heading = document.createElement('h3');
                heading.textContent = 'Start the conversation';
                const description = document.createElement('p');
                description.textContent = 'Send a note about what you would like to work on or confirm your online session plans.';
                empty.append(heading, description);
                messageList.append(empty);
                return;
            }

            let currentDay = '';
            for (const message of conversation.messages) {
                const day = formatDay(message.sentAt);
                if (day !== currentDay) {
                    currentDay = day;
                    const divider = document.createElement('div');
                    divider.className = 'message-date-divider';
                    const label = document.createElement('span');
                    label.textContent = day;
                    divider.append(label);
                    messageList.append(divider);
                }

                const entry = document.createElement('article');
                entry.className = `message-entry${message.sender === 'self' ? ' is-own' : ''}`;
                const avatar = document.createElement('span');
                avatar.className = `message-entry-avatar${message.sender === 'self' ? ' is-own' : ''}`;
                avatar.textContent = message.sender === 'self' ? 'You' : initials(conversation.peer);
                avatar.setAttribute('aria-hidden', 'true');

                const body = document.createElement('div');
                body.className = 'message-entry-body';
                const heading = document.createElement('div');
                heading.className = 'message-entry-heading';
                const sender = document.createElement('strong');
                sender.textContent = message.sender === 'self' ? 'You' : conversation.peer;
                const time = document.createElement('time');
                time.dateTime = message.sentAt;
                time.textContent = formatTime(message.sentAt);
                const text = document.createElement('p');
                text.textContent = message.text;
                heading.append(sender, time);
                body.append(heading, text);
                entry.append(avatar, body);
                messageList.append(entry);
            }
            messageList.scrollTop = messageList.scrollHeight;
        }

        function openConversation(conversation) {
            selectedId = conversation.id;
            selectionEmpty.hidden = true;
            thread.hidden = false;
            workspace.dataset.chatOpen = 'true';
            peerAvatar.textContent = initials(conversation.peer);
            subjectHeading.textContent = conversation.subject;
            peerHeading.textContent = `${conversation.peerRole} · ${conversation.peer}`;
            sessionTitle.textContent = `${conversation.title} · ${conversation.sessionStatus}`;
            sessionTime.textContent = formatSessionTime(conversation.sessionTime);
            setStatus(status, '');
            renderMessages(conversation);
            renderConversationList();
        }

        list.addEventListener('click', event => {
            const button = event.target.closest('[data-message-session-id]');
            if (!button) return;
            const conversation = conversations.find(item => item.id === button.dataset.messageSessionId);
            if (conversation) openConversation(conversation);
        });

        search.addEventListener('input', renderConversationList);
        workspace.querySelector('[data-message-back]').addEventListener('click', () => {
            delete workspace.dataset.chatOpen;
            selectionEmpty.hidden = false;
            thread.hidden = true;
            selectedId = '';
            renderConversationList();
        });

        form.addEventListener('submit', event => {
            event.preventDefault();
            const conversation = selectedConversation();
            const text = input.value.trim();
            if (!conversation || !text) return;

            const message = {
                sender: 'self',
                text: text.slice(0, maximumMessageLength),
                sentAt: new Date().toISOString()
            };
            const nextMessages = [...conversation.messages, message];
            let saved = false;
            if (canPersist) {
                const nextStore = Object.assign(Object.create(null), persistedMessages, {
                    [conversation.id]: nextMessages
                });
                try {
                    localStorage.setItem(messageStorageKey, JSON.stringify(nextStore));
                    Object.assign(persistedMessages, nextStore);
                    saved = true;
                } catch (error) {
                    console.error('Unable to save PALs demo message:', error);
                }
            }

            conversation.messages = nextMessages;
            renderMessages(conversation);
            renderConversationList();
            input.value = '';
            input.style.height = '';
            characterCount.textContent = `0 / ${maximumMessageLength}`;
            sendButton.disabled = true;
            setStatus(status, saved
                ? 'Demo message saved in this browser only. It was not delivered to your learning partner.'
                : 'Demo message added for this page only. Browser storage is unavailable and it was not delivered.');
            input.focus();
        });

        input.addEventListener('input', () => {
            characterCount.textContent = `${input.value.length} / ${maximumMessageLength}`;
            sendButton.disabled = !input.value.trim();
            input.style.height = 'auto';
            input.style.height = `${Math.min(input.scrollHeight, 160)}px`;
        });
        input.addEventListener('keydown', event => {
            if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
                event.preventDefault();
                if (!sendButton.disabled) form.requestSubmit();
            }
        });

        workspace.querySelectorAll('[data-message-reply]').forEach(button => {
            button.addEventListener('click', () => {
                input.value = button.dataset.messageReply;
                input.dispatchEvent(new Event('input'));
                input.focus();
            });
        });

        renderConversationList();
        const requestedConversation = selectedConversation();
        if (selectedId && requestedConversation) {
            openConversation(requestedConversation);
        } else if (selectedId) {
            setError(errorElement, 'The selected session is not available in this browser.');
        }
    }

    window.addEventListener('pals:page-loaded', event => {
        if (event.detail?.pageUrl === 'pages/messages.html') showChatPage();
    });
})();
