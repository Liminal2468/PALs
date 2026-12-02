(() => {
    const maxLength = 2000;
    let refreshTimer = null;

    async function api(path, options = {}) {
        const response = await fetch(`/api/v1${path}`, {
            credentials: 'same-origin',
            cache: 'no-store',
            ...options,
            headers: { 'Content-Type': 'application/json', ...(options.headers || {}) }
        });
        const body = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(body?.error?.message || `Request failed (${response.status}).`);
        return body;
    }

    function initials(name) {
        return String(name || '').trim().split(/\s+/).slice(0, 2)
            .map(part => part[0] || '').join('').toUpperCase() || 'P';
    }

    function formatTime(value) {
        const date = new Date(value);
        return Number.isNaN(date.getTime())
            ? ''
            : date.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
    }

    function formatDate(value) {
        const date = new Date(value);
        return Number.isNaN(date.getTime())
            ? ''
            : date.toLocaleString(undefined, {
                weekday: 'short',
                month: 'short',
                day: 'numeric',
                hour: 'numeric',
                minute: '2-digit'
            });
    }

    function setStatus(element, message, isError = false) {
        element.textContent = message;
        element.classList.toggle('form-status-error', isError);
    }

    function initializeMessages() {
        const workspace = document.querySelector('[data-message-workspace]');
        if (!workspace) return;

        const conversationList = workspace.querySelector('[data-message-conversation-list]');
        const search = workspace.querySelector('[data-message-search]');
        const emptyList = workspace.querySelector('[data-message-list-empty]');
        const selectionEmpty = workspace.querySelector('[data-message-selection-empty]');
        const thread = workspace.querySelector('[data-message-thread]');
        const messageList = workspace.querySelector('[data-message-list]');
        const form = workspace.querySelector('[data-message-form]');
        const input = form.querySelector('textarea');
        const sendButton = form.querySelector('[data-message-send]');
        const count = form.querySelector('[data-message-character-count]');
        const status = form.querySelector('[data-message-status]');
        const errorElement = document.querySelector('[data-message-error]');
        const conversationsCount = workspace.querySelector('[data-message-count]');
        const conversations = new Map();
        let selectedConversationId = null;
        let currentUserId = null;
        let pendingClientMessageId = null;
        let pendingMessageText = null;
        let messagesRequest = 0;

        function setError(message) {
            errorElement.textContent = message;
            errorElement.hidden = !message;
        }

        function renderList() {
            const query = search.value.trim().toLocaleLowerCase();
            const filtered = [...conversations.values()].filter(conversation =>
                `${conversation.subject} ${conversation.peerName || ''} ${conversation.peerRole || ''}`
                    .toLocaleLowerCase().includes(query));
            conversationList.replaceChildren();
            conversationsCount.textContent = String(conversations.size);
            emptyList.hidden = filtered.length > 0;
            emptyList.textContent = conversations.size === 0
                ? 'No conversations yet. They appear when you have a tutoring session.'
                : 'No conversations match your search.';

            for (const conversation of filtered) {
                const button = document.createElement('button');
                button.className = 'message-conversation';
                button.type = 'button';
                button.setAttribute('aria-pressed', String(conversation.id === selectedConversationId));

                const avatar = document.createElement('span');
                avatar.className = 'message-conversation-avatar';
                avatar.textContent = initials(conversation.peerName || conversation.subject);
                avatar.setAttribute('aria-hidden', 'true');

                const copy = document.createElement('span');
                copy.className = 'message-conversation-copy';
                const title = document.createElement('strong');
                title.textContent = conversation.subject || 'Study session';
                const peer = document.createElement('span');
                peer.className = 'message-conversation-peer';
                peer.textContent = conversation.peerName || 'Study partner';
                const preview = document.createElement('span');
                preview.className = 'message-conversation-preview';
                preview.textContent = conversation.lastMessage || 'Start the conversation';
                copy.append(title, peer, preview);

                const meta = document.createElement('span');
                meta.className = 'message-conversation-meta';
                const label = document.createElement('span');
                label.className = 'message-session-status';
                label.textContent = conversation.sessionStatus.replaceAll('_', ' ');
                const time = document.createElement('time');
                time.className = 'message-conversation-time';
                if (conversation.lastMessageSentAt) {
                    time.dateTime = conversation.lastMessageSentAt;
                    time.textContent = formatTime(conversation.lastMessageSentAt);
                }
                meta.append(label, time);
                button.append(avatar, copy, meta);
                button.addEventListener('click', () => openConversation(conversation.id));
                conversationList.append(button);
            }
        }

        function renderMessages(items) {
            messageList.replaceChildren();
            for (const message of items) {
                const isOwn = Number(message.senderUserId) === currentUserId;
                const entry = document.createElement('article');
                entry.className = `message-entry${isOwn ? ' is-own' : ''}`;

                const avatar = document.createElement('span');
                avatar.className = `message-entry-avatar${isOwn ? ' is-own' : ''}`;
                avatar.textContent = isOwn ? 'You' : initials(message.senderName);
                avatar.setAttribute('aria-hidden', 'true');

                const body = document.createElement('div');
                body.className = 'message-entry-body';
                const heading = document.createElement('div');
                heading.className = 'message-entry-heading';
                const sender = document.createElement('strong');
                sender.textContent = isOwn ? 'You' : message.senderName;
                const time = document.createElement('time');
                time.dateTime = message.sentAt;
                time.textContent = formatTime(message.sentAt);
                const text = document.createElement('p');
                text.textContent = message.message;
                heading.append(sender, time);
                body.append(heading, text);
                entry.append(avatar, body);
                messageList.append(entry);
            }
            messageList.scrollTop = messageList.scrollHeight;
        }

        async function loadMessages(conversationId) {
            const request = ++messagesRequest;
            const result = await api(`/chat/conversations/${conversationId}/messages?limit=50`);
            if (request !== messagesRequest || selectedConversationId !== conversationId) return;
            renderMessages(result.items || []);
        }

        async function openConversation(conversationId) {
            const conversation = conversations.get(conversationId);
            if (!conversation) return;
            selectedConversationId = conversationId;
            selectionEmpty.hidden = true;
            thread.hidden = false;
            workspace.dataset.chatOpen = 'true';
            setStatus(status, '');
            setError('');

            workspace.querySelector('[data-message-subject]').textContent = conversation.subject || 'Study session';
            workspace.querySelector('[data-message-peer]').textContent =
                `${conversation.peerName || 'Study partner'}${conversation.peerRole ? ` · ${conversation.peerRole}` : ''}`;
            workspace.querySelector('[data-message-peer-avatar]').textContent = initials(conversation.peerName || conversation.subject);
            workspace.querySelector('[data-message-session-title]').textContent = conversation.subject || 'Study session';
            const sessionTime = workspace.querySelector('[data-message-session-time]');
            sessionTime.dateTime = conversation.scheduledStartUtc;
            sessionTime.textContent = formatDate(conversation.scheduledStartUtc);
            workspace.querySelector('[data-message-session-status]').textContent =
                conversation.sessionStatus.replaceAll('_', ' ');

            const closed = conversation.sessionStatus === 'cancelled' || conversation.sessionStatus === 'no_show';
            input.disabled = closed;
            sendButton.disabled = closed || !input.value.trim();
            if (closed) setStatus(status, 'This session is closed. Messages can still be read.');

            renderList();
            try {
                await loadMessages(conversationId);
            } catch (error) {
                setError(error.message);
            }
        }

        async function loadConversationList() {
            try {
                const [result, profile] = await Promise.all([
                    api('/chat/conversations'),
                    api('/me')
                ]);
                const account = profile.account || profile;
                currentUserId = Number(account.id);
                conversations.clear();
                for (const conversation of result.items || []) {
                    conversations.set(Number(conversation.id), conversation);
                }
                setError('');
                renderList();
                if (selectedConversationId && conversations.has(selectedConversationId)) {
                    await loadMessages(selectedConversationId);
                } else if (selectedConversationId) {
                    selectedConversationId = null;
                    thread.hidden = true;
                    selectionEmpty.hidden = false;
                    delete workspace.dataset.chatOpen;
                }
            } catch (error) {
                emptyList.hidden = false;
                emptyList.textContent = 'Conversations could not be loaded.';
                setError(error.message);
            }
        }

        search.addEventListener('input', renderList);
        workspace.querySelector('[data-message-back]').addEventListener('click', () => {
            selectedConversationId = null;
            selectionEmpty.hidden = false;
            thread.hidden = true;
            delete workspace.dataset.chatOpen;
            renderList();
        });
        workspace.querySelectorAll('[data-message-reply]').forEach(button => {
            button.addEventListener('click', () => {
                input.value = button.dataset.messageReply;
                input.dispatchEvent(new Event('input'));
                input.focus();
            });
        });

        input.addEventListener('input', () => {
            count.textContent = `${input.value.length} / ${maxLength}`;
            sendButton.disabled = !input.value.trim() || input.disabled;
            input.style.height = 'auto';
            input.style.height = `${Math.min(input.scrollHeight, 160)}px`;
        });
        input.addEventListener('keydown', event => {
            if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
                event.preventDefault();
                if (!sendButton.disabled) form.requestSubmit();
            }
        });
        form.addEventListener('submit', async event => {
            event.preventDefault();
            const message = input.value.trim();
            if (!selectedConversationId || !message || message.length > maxLength) return;
            if (message !== pendingMessageText) {
                pendingClientMessageId = crypto.randomUUID();
                pendingMessageText = message;
            }
            sendButton.disabled = true;
            setStatus(status, 'Sending…');
            try {
                await api(`/chat/conversations/${selectedConversationId}/messages`, {
                    method: 'POST',
                    body: JSON.stringify({
                        clientMessageId: pendingClientMessageId,
                        message
                    })
                });
                input.value = '';
                input.dispatchEvent(new Event('input'));
                pendingClientMessageId = null;
                pendingMessageText = null;
                await loadConversationList();
                setStatus(status, 'Message sent.');
                input.focus();
            } catch (error) {
                sendButton.disabled = false;
                setStatus(status, error.message, true);
            }
        });

        renderList();
        void loadConversationList();
        refreshTimer = window.setInterval(() => void loadConversationList(), 15000);
    }

    window.addEventListener('pals:page-loaded', event => {
        if (refreshTimer) {
            window.clearInterval(refreshTimer);
            refreshTimer = null;
        }
        if (event.detail?.pageUrl === 'messages') initializeMessages();
    });
})();
