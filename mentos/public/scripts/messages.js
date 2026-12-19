(() => {
    const maxLength = 2000;
    const reactions = ['👍', '❤️', '😂', '😮', '😢', '🎉'];
    let refreshTimer = null;
    let cleanupCurrentMessages = null;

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

    function formatDateTime(value) {
        const date = new Date(value);
        return Number.isNaN(date.getTime()) ? '—' : date.toLocaleString();
    }

    function initializeMessages() {
        const workspace = document.querySelector('[data-message-workspace]');
        if (!workspace) return;

        const conversationList = workspace.querySelector('[data-message-conversation-list]');
        const search = workspace.querySelector('[data-message-search]');
        const studentSearch = workspace.querySelector('[data-message-student-search]');
        const studentSearchInput = workspace.querySelector('[data-message-student-search-input]');
        const studentSearchResults = workspace.querySelector('[data-message-student-search-results]');
        const studentSearchEmpty = workspace.querySelector('[data-message-student-search-empty]');
        const emptyList = workspace.querySelector('[data-message-list-empty]');
        const selectionEmpty = workspace.querySelector('[data-message-selection-empty]');
        const thread = workspace.querySelector('[data-message-thread]');
        const messageList = workspace.querySelector('[data-message-list]');
        const form = workspace.querySelector('[data-message-form]');
        const input = form.querySelector('textarea');
        const sendButton = form.querySelector('[data-message-send]');
        const quickReplies = workspace.querySelector('.message-quick-replies');
        const quickRepliesToggle = form.querySelector('[data-message-quick-replies-toggle]');
        const sendOptionsToggle = form.querySelector('[data-message-send-options-toggle]');
        const sendOptionsMenu = form.querySelector('[data-message-send-options-menu]');
        const sendOnEnter = form.querySelector('[data-message-send-on-enter]');
        const composerHint = form.querySelector('[data-message-composer-hint]');
        const count = form.querySelector('[data-message-character-count]');
        const status = form.querySelector('[data-message-status]');
        const typingIndicator = form.querySelector('[data-message-typing]');
        const typingLabel = form.querySelector('[data-message-typing-label]');
        const announcementNote = workspace.querySelector('[data-announcement-note]');
        const errorElement = document.querySelector('[data-message-error]');
        const conversationsCount = workspace.querySelector('[data-message-count]');
        const sessionOffer = workspace.querySelector('[data-chat-session-offer]');
        const sessionOfferTitle = workspace.querySelector('[data-chat-session-offer-title]');
        const sessionOfferDescription = workspace.querySelector('[data-chat-session-offer-description]');
        const sessionOfferStatus = workspace.querySelector('[data-chat-session-offer-status]');
        const sessionOfferActions = workspace.querySelector('[data-chat-session-offer-actions]');
        const requestDispositionActions = workspace.querySelector('[data-chat-request-dispositions]');
        const profileHost = workspace.querySelector('[data-message-profile-host]');
        const conversations = new Map();
        let selectedConversationId = null;
        let activeChannel = null;
        let currentUserId = null;
        let currentUserRole = 'student';
        let pendingClientMessageId = null;
        let pendingMessageText = null;
        let pendingSend = null;
        let messagesRequest = 0;
        let studentSearchRequest = 0;
        let studentSearchTimer = null;
        let typingPollTimer = null;
        let typingHeartbeatTimer = null;
        let typingIdleTimer = null;
        let typingConversationId = null;
        let typingUpdateQueue = Promise.resolve();
        let statusMessage = '';
        let statusIsError = false;
        let statusMessageId = null;
        let statusEntry = null;
        let typingErrorMessage = null;
        let activeSenderMenuTrigger = null;
        let activeMessageContextEntry = null;
        let sessionOfferRequest = 0;
        let maintenancePhase = window.PalsMaintenanceState?.phase || 'none';
        let composerClosed = false;
        let maintenanceStatusActive = false;
        let profileDialogPromise = null;

        function setQuickRepliesOpen(open) {
            quickReplies.hidden = !open;
            quickRepliesToggle.setAttribute('aria-expanded', String(open));
            quickRepliesToggle.setAttribute('aria-label', open ? 'Hide quick replies' : 'Show quick replies');
        }

        function closeSenderMenus(restoreFocus = false) {
            messageList.querySelectorAll('[data-message-sender-menu]').forEach(menu => {
                menu.hidden = true;
            });
            messageList.querySelectorAll('[data-message-sender-menu-toggle]').forEach(toggle => {
                toggle.setAttribute('aria-expanded', 'false');
            });
            const trigger = activeSenderMenuTrigger;
            const messageEntry = activeMessageContextEntry;
            activeSenderMenuTrigger = null;
            messageList.querySelectorAll('[data-message-context-menu]').forEach(menu => {
                menu.hidden = true;
            });
            activeMessageContextEntry = null;
            messageList.querySelectorAll('.message-entry[aria-haspopup="menu"]').forEach(entry => {
                entry.setAttribute('aria-expanded', 'false');
            });
            if (restoreFocus) {
                if (trigger?.isConnected) trigger.focus();
                else if (messageEntry?.isConnected) messageEntry.focus();
            }
        }

        function toggleSenderMenu(trigger) {
            const entry = trigger.closest('.message-entry');
            const menu = entry?.querySelector('[data-message-sender-menu]');
            if (!entry || !menu) return;

            const shouldOpen = menu.hidden;
            closeSenderMenus();
            if (!shouldOpen) return;

            menu.hidden = false;
            entry.querySelectorAll('[data-message-sender-menu-toggle]').forEach(toggle => {
                toggle.setAttribute('aria-expanded', 'true');
            });
            activeSenderMenuTrigger = trigger;

            const anchor = trigger.getBoundingClientRect();
            const menuBounds = menu.getBoundingClientRect();
            const left = Math.max(8, Math.min(anchor.left, window.innerWidth - menuBounds.width - 8));
            const below = anchor.bottom + 4;
            const top = below + menuBounds.height <= window.innerHeight - 8
                ? below
                : Math.max(8, anchor.top - menuBounds.height - 4);
            menu.style.left = `${left}px`;
            menu.style.top = `${top}px`;
            menu.querySelector('[data-message-view-profile]')?.focus();
        }

        function openMessageContextMenu(entry, x, y) {
            const menu = entry.querySelector('[data-message-context-menu]');
            if (!menu || activeChannel !== 'conversation') return;

            closeSenderMenus();
            menu.hidden = false;
            activeMessageContextEntry = entry;
            entry.setAttribute('aria-expanded', 'true');

            const bounds = menu.getBoundingClientRect();
            const left = Math.max(8, Math.min(x, window.innerWidth - bounds.width - 8));
            const top = Math.max(8, Math.min(y, window.innerHeight - bounds.height - 8));
            menu.style.left = `${left}px`;
            menu.style.top = `${top}px`;
            menu.querySelector('[data-message-hide]')?.focus();
        }

        function handleMessageContextMenu(event) {
            const target = event.target instanceof Element ? event.target : null;
            const entry = target?.closest('.message-entry');
            if (!entry || activeChannel !== 'conversation') return;

            event.preventDefault();
            openMessageContextMenu(entry, event.clientX, event.clientY);
        }

        function handleMessageListKeydown(event) {
            const contextMenu = messageList.querySelector('[data-message-context-menu]:not([hidden])');
            if (event.key === 'Escape' && (contextMenu || messageList.querySelector('[data-message-sender-menu]:not([hidden])'))) {
                event.preventDefault();
                closeSenderMenus(true);
                return;
            }

            if (event.key !== 'ContextMenu' && event.key !== 'Apps'
                && !(event.key === 'F10' && event.shiftKey)) return;
            const target = event.target instanceof Element ? event.target : null;
            const entry = target?.closest('.message-entry');
            if (!entry) return;

            event.preventDefault();
            const bounds = entry.getBoundingClientRect();
            openMessageContextMenu(entry, bounds.left + 12, bounds.top + 12);
        }

        function handleMessageListClick(event) {
            const target = event.target instanceof Element ? event.target : null;
            if (!target) return;

            const trigger = target.closest('[data-message-sender-menu-toggle]');
            if (trigger) {
                toggleSenderMenu(trigger);
            } else if (target.closest('[data-message-hide]')) {
                const button = target.closest('[data-message-hide]');
                closeSenderMenus();
                void hideMessageFromView(button.dataset.messageHide);
            } else if (target.closest('[data-message-view-profile]')) {
                const button = target.closest('[data-message-view-profile]');
                closeSenderMenus();
                void openUserProfile(button.dataset.messageViewProfile);
            } else if (target.closest('[data-report-user]')) {
                closeSenderMenus();
            }
        }

        function handleSenderMenuOutsideClick(event) {
            const target = event.target instanceof Element ? event.target : null;
            if (target?.closest('[data-message-sender-menu-toggle], [data-message-sender-menu], [data-message-context-menu]')) return;
            closeSenderMenus();
        }

        function handleSenderMenuScroll() {
            closeSenderMenus();
        }

        function setSendOptionsOpen(open) {
            sendOptionsMenu.hidden = !open;
            sendOptionsToggle.setAttribute('aria-expanded', String(open));
        }

        function updateComposerHint() {
            const shortcut = sendOnEnter.checked
                ? 'Enter to send · Shift+Enter for a new line'
                : 'Enter for a new line · Use send button to send';
            composerHint.textContent = `${shortcut} · Markdown supported, HTML disabled`;
        }

        function handleOutsideSendOptions(event) {
            if (!sendOptionsMenu.hidden
                && !sendOptionsMenu.contains(event.target)
                && !sendOptionsToggle.contains(event.target)) {
                setSendOptionsOpen(false);
            }
        }

        function setError(message) {
            errorElement.textContent = message;
            errorElement.hidden = !message;
        }

        async function openUserProfile(userId) {
            try {
                if (!profileDialogPromise) {
                    profileDialogPromise = fetch('/components/usrview/modal.user-profile.html', {
                        credentials: 'same-origin',
                        cache: 'no-store'
                    }).then(async response => {
                        if (!response.ok) throw new Error(`Profile viewer could not be loaded (${response.status}).`);
                        const markup = await response.text();
                        const parsed = new DOMParser().parseFromString(markup, 'text/html');
                        const dialog = parsed.querySelector('[data-message-profile-dialog]');
                        if (!dialog) throw new Error('The profile viewer component is invalid.');
                        const imported = document.importNode(dialog, true);
                        profileHost.append(imported);
                        imported.querySelectorAll('[data-message-profile-close]').forEach(button => {
                            button.addEventListener('click', () => imported.close());
                        });
                        imported.addEventListener('click', event => {
                            if (event.target === imported) imported.close();
                        });
                        return imported;
                    }).catch(error => {
                        profileDialogPromise = null;
                        throw error;
                    });
                }

                const dialog = await profileDialogPromise;
                const name = dialog.querySelector('[data-message-profile-name]');
                const role = dialog.querySelector('[data-message-profile-role]');
                const grade = dialog.querySelector('[data-message-profile-grade]');
                const subjects = dialog.querySelector('[data-message-profile-subjects]');
                const bio = dialog.querySelector('[data-message-profile-bio]');
                const status = dialog.querySelector('[data-message-profile-status]');
                name.textContent = 'Loading profile…';
                role.textContent = '';
                grade.textContent = '—';
                subjects.textContent = '—';
                bio.textContent = '';
                status.textContent = '';
                if (!dialog.open) dialog.showModal();
                dialog.querySelector('[data-message-profile-close]').focus();

                const result = await api(`/users/${encodeURIComponent(userId)}/profile`);
                const profile = result.profile;
                name.textContent = profile.displayName || 'PALs member';
                role.textContent = String(profile.role || 'student').replaceAll('_', ' ');
                grade.textContent = [profile.grade, profile.section].filter(Boolean).join(' · ') || 'Not shared';
                subjects.textContent = Array.isArray(profile.subjects) && profile.subjects.length
                    ? profile.subjects.join(', ')
                    : 'No learning interests shared';
                bio.textContent = profile.bio || 'No profile description shared.';
            } catch (error) {
                const dialog = profileHost.querySelector('[data-message-profile-dialog]');
                if (dialog) {
                    dialog.querySelector('[data-message-profile-name]').textContent = 'Profile unavailable';
                    dialog.querySelector('[data-message-profile-status]').textContent = error.message;
                } else {
                    setError(error.message);
                }
            }
        }

        function setTypingError(error) {
            typingErrorMessage = `Typing indicator unavailable: ${error.message}`;
            setError(typingErrorMessage);
        }

        function clearTypingError() {
            if (typingErrorMessage && errorElement.textContent === typingErrorMessage) {
                setError('');
            }
            typingErrorMessage = null;
        }

        function renderStatus() {
            status.textContent = statusMessage;
            status.classList.toggle('form-status-error', statusIsError);
            status.hidden = !statusMessage;

            const entry = statusEntry && messageList.contains(statusEntry)
                ? statusEntry
                : statusMessageId === null
                    ? null
                    : [...messageList.querySelectorAll('.message-entry.is-own')]
                        .find(item => item.dataset.messageId === statusMessageId);
            const bubble = entry?.querySelector('.message-entry-body > p:not(.message-form-status)');
            if (bubble) bubble.after(status);
            else form.append(status);
        }

        function setStatus(message, isError = false, messageId = null, entry = null) {
            statusMessage = message;
            statusIsError = isError;
            statusMessageId = !isError && messageId !== null && messageId !== undefined
                ? String(messageId)
                : null;
            statusEntry = entry;
            renderStatus();
        }

        function applyMaintenanceState(phase = maintenancePhase) {
            maintenancePhase = phase;
            const locked = maintenancePhase === 'maintenance';
            const disabled = locked || composerClosed;
            input.disabled = disabled;
            sendButton.disabled = disabled || Boolean(pendingSend) || !input.value.trim();
            quickRepliesToggle.disabled = disabled;
            sendOptionsToggle.disabled = disabled;
            sendOnEnter.disabled = disabled;
            quickReplies.querySelectorAll('button').forEach(button => {
                button.disabled = disabled;
            });
            studentSearchInput.disabled = locked;
            studentSearchResults.querySelectorAll('[data-message-student-id]').forEach(button => {
                button.disabled = locked;
            });
            if (locked && activeChannel === 'conversation') {
                maintenanceStatusActive = true;
                setStatus('Chat is unavailable during scheduled maintenance. Existing messages remain readable.');
            } else if (maintenanceStatusActive) {
                maintenanceStatusActive = false;
                setStatus(composerClosed ? 'This session is closed. Messages can still be read.' : '');
            }
        }

        function updateTypingState(conversationId, isTyping) {
            const request = typingUpdateQueue
                .catch(() => {})
                .then(() => api(`/chat/conversations/${conversationId}/typing`, {
                    method: 'POST',
                    body: JSON.stringify({ isTyping })
                }));
            typingUpdateQueue = request;
            void request.then(clearTypingError).catch(error => {
                if (selectedConversationId === conversationId) setTypingError(error);
            });
        }

        function stopTyping() {
            if (typingIdleTimer) window.clearTimeout(typingIdleTimer);
            if (typingHeartbeatTimer) window.clearInterval(typingHeartbeatTimer);
            typingIdleTimer = null;
            typingHeartbeatTimer = null;
            if (typingConversationId === null) return;

            const conversationId = typingConversationId;
            typingConversationId = null;
            updateTypingState(conversationId, false);
        }

        function noteTyping() {
            const conversationId = selectedConversationId;
            if (activeChannel !== 'conversation' || !conversationId || input.disabled) return;
            if (!input.value.trim()) {
                stopTyping();
                return;
            }

            if (typingConversationId !== conversationId) {
                stopTyping();
                typingConversationId = conversationId;
                updateTypingState(conversationId, true);
                typingHeartbeatTimer = window.setInterval(() => {
                    if (typingConversationId === conversationId && activeChannel === 'conversation') {
                        updateTypingState(conversationId, true);
                    }
                }, 4000);
            }

            if (typingIdleTimer) window.clearTimeout(typingIdleTimer);
            typingIdleTimer = window.setTimeout(stopTyping, 1600);
        }

        async function pollTyping() {
            const conversationId = selectedConversationId;
            if (activeChannel !== 'conversation' || !conversationId) {
                typingIndicator.hidden = true;
                return;
            }

            try {
                const result = await api(`/chat/conversations/${conversationId}/typing`);
                if (selectedConversationId !== conversationId || activeChannel !== 'conversation') return;
                clearTypingError();
                typingIndicator.hidden = !result.isTyping;
                const conversation = conversations.get(conversationId);
                typingLabel.textContent = result.isTyping
                    ? `${conversation?.peerName || 'Your study partner'} is typing`
                    : '';
            } catch (error) {
                if (selectedConversationId !== conversationId) return;
                typingIndicator.hidden = true;
                setTypingError(error);
            }
        }

        function renderList() {
            const query = search.value.trim().toLocaleLowerCase();
            const filtered = [...conversations.values()].filter(conversation =>
                `${conversation.subject} ${conversation.peerName || ''} ${conversation.peerRole || ''}`
                    .toLocaleLowerCase().includes(query));
            const groups = new Map();
            for (const conversation of filtered) {
                const key = conversation.peerUserId == null
                    ? `conversation:${conversation.id}`
                    : `peer:${conversation.peerUserId}`;
                const group = groups.get(key) || [];
                group.push(conversation);
                groups.set(key, group);
            }
            conversationList.replaceChildren();
            conversationsCount.textContent = String(groups.size);
            emptyList.hidden = groups.size > 0;
            emptyList.textContent = conversations.size === 0
                ? 'No conversations yet. Start a student message or wait for a tutoring session.'
                : 'No conversations match your search.';

            const timestamp = conversation => {
                const parsed = Date.parse(conversation.lastMessageSentAt || conversation.scheduledStartUtc || '');
                return Number.isNaN(parsed) ? 0 : parsed;
            };
            for (const group of groups.values()) {
                group.sort((first, second) => timestamp(second) - timestamp(first));
                if (group.length > 1) {
                    const latest = group[0];
                    const latestMessage = group.find(conversation => conversation.lastMessage) || latest;
                    const details = document.createElement('details');
                    details.className = 'message-peer-group';
                    details.open = group.some(conversation => conversation.id === selectedConversationId);
                    const summary = document.createElement('summary');
                    summary.className = 'message-peer-summary';
                    const avatar = document.createElement('span');
                    avatar.className = 'message-conversation-avatar';
                    avatar.textContent = initials(latest.peerName || latest.subject);
                    avatar.setAttribute('aria-hidden', 'true');
                    const copy = document.createElement('span');
                    copy.className = 'message-conversation-copy';
                    const name = document.createElement('strong');
                    name.textContent = latest.peerName || 'Study partner';
                    const preview = document.createElement('span');
                    preview.className = 'message-conversation-preview';
                    preview.textContent = latestMessage.lastMessage || `${group.length} conversations`;
                    copy.append(name, preview);
                    const meta = document.createElement('span');
                    meta.className = 'message-peer-group-count';
                    meta.textContent = `${group.length} chats`;
                    summary.append(avatar, copy, meta);
                    const children = document.createElement('div');
                    children.className = 'message-peer-group-items';
                    for (const conversation of group) {
                        children.append(createConversationButton(conversation));
                    }
                    details.append(summary, children);
                    conversationList.append(details);
                    continue;
                }
                conversationList.append(createConversationButton(group[0]));
            }
        }

        function createConversationButton(conversation) {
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
            title.textContent = conversation.sessionStatus === 'direct'
                ? 'Direct message'
                : conversation.subject || 'Study session';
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
            label.textContent = conversation.sessionStatus === 'direct'
                ? 'Direct message'
                : conversation.sessionStatus.replaceAll('_', ' ');
            const time = document.createElement('time');
            time.className = 'message-conversation-time';
            if (conversation.lastMessageSentAt) {
                time.dateTime = conversation.lastMessageSentAt;
                time.textContent = formatTime(conversation.lastMessageSentAt);
            }
            meta.append(label, time);
            button.append(avatar, copy, meta);
            button.addEventListener('click', () => openConversation(conversation.id));
            return button;
        }

        function renderPendingMessage() {
            if (!pendingSend || pendingSend.conversationId !== selectedConversationId) return;

            const entry = document.createElement('article');
            entry.className = 'message-entry is-own is-pending';
            entry.dataset.pendingMessageId = pendingSend.clientMessageId;

            const avatar = document.createElement('span');
            avatar.className = 'message-entry-avatar is-own';
            avatar.textContent = 'You';
            avatar.setAttribute('aria-hidden', 'true');

            const body = document.createElement('div');
            body.className = 'message-entry-body';
            const heading = document.createElement('div');
            heading.className = 'message-entry-heading';
            const sender = document.createElement('strong');
            sender.textContent = 'You';
            const role = document.createElement('span');
            role.className = `message-role-tag is-${String(currentUserRole).replace(/[^a-z0-9_-]/gi, '')}`;
            role.textContent = currentUserRole.replaceAll('_', ' ');
            const time = document.createElement('time');
            time.dateTime = new Date().toISOString();
            time.textContent = formatTime(time.dateTime);
            const text = document.createElement('div');
            text.className = 'chat-markdown message-entry-markdown';
            PalsMarkdown.append(text, pendingSend.message);
            heading.append(sender, role, time);
            body.append(heading, text);
            entry.append(avatar, body);
            messageList.append(entry);
            pendingSend.entry = entry;
            if (statusMessage === 'Sending…') statusEntry = entry;
        }

        function renderMessages(items) {
            closeSenderMenus();
            messageList.replaceChildren();
            const visibleMessages = pendingSend?.conversationId === selectedConversationId
                ? items.filter(message => message.clientMessageId !== pendingSend.clientMessageId)
                : items;
            for (const message of visibleMessages) {
                const isOwn = Number(message.senderUserId) === currentUserId;
                const entry = document.createElement('article');
                entry.className = `message-entry${isOwn ? ' is-own' : ''}`;
                entry.dataset.messageId = String(message.id);
                entry.tabIndex = 0;
                entry.setAttribute('aria-label', `Message from ${isOwn ? 'you' : (message.senderName || 'study partner')}`);
                entry.setAttribute('aria-haspopup', 'menu');
                entry.setAttribute('aria-expanded', 'false');
                entry.setAttribute('aria-keyshortcuts', 'Shift+F10');

                const avatar = document.createElement(isOwn ? 'span' : 'button');
                avatar.className = `message-entry-avatar${isOwn ? ' is-own' : ' message-sender-profile-toggle'}`;
                avatar.textContent = isOwn ? 'You' : initials(message.senderName);
                if (isOwn) avatar.setAttribute('aria-hidden', 'true');

                const body = document.createElement('div');
                body.className = 'message-entry-body';
                const heading = document.createElement('div');
                heading.className = 'message-entry-heading';
                const sender = document.createElement(isOwn ? 'strong' : 'button');
                sender.textContent = isOwn ? 'You' : (message.senderName || 'Study partner');
                const role = document.createElement('span');
                role.className = `message-role-tag is-${String(message.senderRole || 'student').replace(/[^a-z0-9_-]/gi, '')}`;
                role.textContent = String(message.senderRole || 'student').replaceAll('_', ' ');
                const time = document.createElement('time');
                time.dateTime = message.sentAt;
                time.textContent = formatTime(message.sentAt);
                const text = document.createElement('div');
                text.className = 'chat-markdown message-entry-markdown';
                PalsMarkdown.append(text, message.message);
                if (!isOwn) {
                    const menuId = `message-sender-menu-${message.id}`;
                    for (const toggle of [avatar, sender]) {
                        toggle.type = 'button';
                        toggle.dataset.messageSenderMenuToggle = '';
                        toggle.setAttribute('aria-haspopup', 'menu');
                        toggle.setAttribute('aria-expanded', 'false');
                        toggle.setAttribute('aria-controls', menuId);
                    }
                    avatar.setAttribute('aria-label', `Actions for ${message.senderName || 'this user'}`);
                    sender.className = 'message-sender-name';
                }
                heading.append(sender, role, time);
                body.append(heading, text);
                if (!isOwn) {
                    const menu = document.createElement('div');
                    menu.className = 'message-sender-context-menu';
                    menu.id = `message-sender-menu-${message.id}`;
                    menu.hidden = true;
                    menu.dataset.messageSenderMenu = '';
                    menu.setAttribute('role', 'menu');
                    menu.setAttribute('aria-label', `Actions for ${message.senderName || 'this user'}`);

                    const viewProfile = document.createElement('button');
                    viewProfile.className = 'message-report-menu-item';
                    viewProfile.type = 'button';
                    viewProfile.setAttribute('role', 'menuitem');
                    viewProfile.dataset.messageViewProfile = String(message.senderUserId);
                    viewProfile.textContent = 'View profile';

                    const report = document.createElement('button');
                    report.className = 'message-report-menu-item';
                    report.type = 'button';
                    report.setAttribute('role', 'menuitem');
                    report.dataset.reportUser = '';
                    report.dataset.reportUserId = String(message.senderUserId);
                    report.dataset.reportUserName = message.senderName || 'this user';
                    report.dataset.reportConversationId = String(selectedConversationId);
                    report.dataset.reportMessageId = String(message.id);
                    report.textContent = 'Report user';
                    menu.append(viewProfile, report);
                    body.append(menu);
                }

                const reactionBar = document.createElement('div');
                reactionBar.className = 'message-reaction-bar';
                reactionBar.setAttribute('aria-label', 'Reactions');
                for (const reaction of message.reactions || []) {
                    const button = document.createElement('button');
                    button.className = 'message-reaction';
                    button.type = 'button';
                    button.setAttribute('aria-pressed', String(Boolean(reaction.reactedByMe)));
                    const reactorNames = Array.isArray(reaction.reactors) ? reaction.reactors : [];
                    button.setAttribute('aria-label',
                        `${reaction.count} ${reaction.reaction} reactions${reactorNames.length ? ` by ${reactorNames.join(', ')}` : ''}`);
                    if (reactorNames.length) {
                        button.title = `Reacted by ${reactorNames.join(', ')}`;
                    }
                    button.textContent = `${reaction.reaction} ${reaction.count}`;
                    button.addEventListener('click', () => void toggleReaction(message.id, reaction.reaction));
                    reactionBar.append(button);
                }

                const picker = document.createElement('div');
                picker.className = 'message-reaction-picker';
                picker.hidden = true;
                picker.setAttribute('aria-label', 'Choose a reaction');
                for (const reaction of reactions) {
                    const button = document.createElement('button');
                    button.type = 'button';
                    button.setAttribute('aria-label', `React with ${reaction}`);
                    button.textContent = reaction;
                    button.addEventListener('click', () => void toggleReaction(message.id, reaction));
                    picker.append(button);
                }

                const addReaction = document.createElement('button');
                addReaction.className = 'message-add-reaction';
                addReaction.type = 'button';
                addReaction.setAttribute('aria-label', 'Add a reaction');
                addReaction.setAttribute('aria-expanded', 'false');
                addReaction.textContent = '+';
                addReaction.addEventListener('click', () => {
                    picker.hidden = !picker.hidden;
                    addReaction.setAttribute('aria-expanded', String(!picker.hidden));
                });
                const hideMessage = document.createElement('button');
                hideMessage.className = 'message-hide-button';
                hideMessage.type = 'button';
                hideMessage.dataset.messageHide = String(message.id);
                hideMessage.setAttribute('role', 'menuitem');
                hideMessage.setAttribute('aria-label', 'Hide this message from your view');
                hideMessage.textContent = 'Hide for me';
                const contextMenu = document.createElement('div');
                contextMenu.className = 'message-action-context-menu';
                contextMenu.id = `message-action-menu-${message.id}`;
                contextMenu.hidden = true;
                contextMenu.dataset.messageContextMenu = '';
                contextMenu.setAttribute('role', 'menu');
                contextMenu.setAttribute('aria-label', `Actions for message from ${isOwn ? 'you' : (message.senderName || 'study partner')}`);
                entry.setAttribute('aria-controls', contextMenu.id);
                contextMenu.append(hideMessage);
                reactionBar.append(addReaction, picker);
                body.append(reactionBar, contextMenu);
                text.addEventListener('dblclick', () => void toggleReaction(message.id, '👍'));
                entry.append(avatar, body);
                messageList.append(entry);
            }
            renderPendingMessage();
            renderStatus();
            messageList.scrollTop = messageList.scrollHeight;
        }

        function renderAnnouncements(items) {
            closeSenderMenus();
            messageList.replaceChildren();
            if (!items.length) {
                const empty = document.createElement('p');
                empty.className = 'message-announcements-empty';
                empty.textContent = 'There are no system announcements yet.';
                messageList.append(empty);
                return;
            }

            for (const announcement of items) {
                const entry = document.createElement('article');
                entry.className = 'announcement-message message-announcement-entry';
                const publishedAt = announcement.published_at;
                const authorName = announcement.author_name;
                const header = document.createElement('div');
                header.className = 'announcement-message-header';
                const author = document.createElement('div');
                author.className = 'announcement-message-author';
                const avatar = document.createElement('span');
                avatar.className = 'announcement-message-avatar';
                avatar.textContent = String(authorName || 'P').trim().slice(0, 1).toUpperCase();
                const authorDetails = document.createElement('div');
                const name = document.createElement('strong');
                name.textContent = authorName || 'PALs staff';
                const meta = document.createElement('span');
                const audience = String(announcement.audience_role || 'all_learners').replaceAll('_', ' ');
                meta.textContent = `${audience} · ${formatDateTime(publishedAt)}`;
                authorDetails.append(name, meta);
                author.append(avatar, authorDetails);
                const state = document.createElement('span');
                state.className = 'announcement-message-state';
                state.textContent = announcement.status || 'published';
                header.append(author, state);
                const title = document.createElement('h4');
                title.textContent = announcement.title || 'PALs announcement';
                const text = document.createElement('div');
                text.className = 'chat-markdown announcement-message-body';
                PalsMarkdown.append(text, announcement.message_body || '');
                entry.append(header, title, text);
                messageList.append(entry);
            }
            messageList.scrollTop = 0;
        }

        async function toggleReaction(messageId, reaction) {
            if (!selectedConversationId || activeChannel !== 'conversation') return;
            try {
                await api(`/chat/messages/${messageId}/reaction`, {
                    method: 'POST',
                    body: JSON.stringify({ reaction })
                });
                await loadMessages(selectedConversationId);
            } catch (error) {
                setError(error.message);
            }
        }

        async function loadMessages(conversationId) {
            const request = ++messagesRequest;
            const result = await api(`/chat/conversations/${conversationId}/messages?limit=50`);
            if (request !== messagesRequest || selectedConversationId !== conversationId) return;
            renderMessages(result.items || []);
        }

        async function hideMessageFromView(messageId) {
            if (!messageId || !selectedConversationId || activeChannel !== 'conversation') return;
            const conversationId = selectedConversationId;
            try {
                await api(`/chat/messages/${encodeURIComponent(messageId)}`, { method: 'DELETE' });
                if (selectedConversationId === conversationId && activeChannel === 'conversation')
                    await loadMessages(conversationId);
                await loadConversationList();
            } catch (error) {
                setError(error.message);
            }
        }

        async function loadAnnouncements() {
            try {
                const result = await api('/chat/announcements');
                if (activeChannel === 'announcements') renderAnnouncements(result.items || []);
            } catch (error) {
                setError(error.message);
            }
        }

        function setSessionOfferStatus(message, isError = false) {
            if (!sessionOfferStatus) return;
            sessionOfferStatus.textContent = message;
            sessionOfferStatus.classList.toggle('form-status-error', isError);
        }

        function hideSessionOffer() {
            if (!sessionOffer) return;
            sessionOffer.hidden = true;
            sessionOffer.removeAttribute('data-session-id');
            sessionOffer.removeAttribute('data-request-id');
            sessionOffer.removeAttribute('data-mode');
            if (sessionOfferActions) sessionOfferActions.hidden = false;
            if (requestDispositionActions) requestDispositionActions.hidden = true;
            setSessionOfferStatus('');
        }

        function renderChatSessionOffer(sessions, conversationId) {
            const conversation = conversations.get(conversationId);
            if (!sessionOffer || !sessionOfferTitle || !sessionOfferDescription
                || !sessionOfferActions || !requestDispositionActions
                || !conversation || activeChannel !== 'conversation') {
                hideSessionOffer();
                return;
            }

            const pendingOffer = sessions.find(session =>
                Number(session.conversation_id) === conversationId
                && session.session_status === 'requested'
                && session.current_participant_role === 'tutee'
                && session.current_participation_status === 'invited'
                && session.learning_request_id);
            if (pendingOffer) {
                const sessionId = String(pendingOffer.id);
                const requestId = String(pendingOffer.learning_request_id);
                const modeChanged = sessionOffer.dataset.mode !== 'offer'
                    || sessionOffer.dataset.sessionId !== sessionId;
                sessionOffer.dataset.mode = 'offer';
                sessionOffer.dataset.sessionId = sessionId;
                sessionOffer.dataset.requestId = requestId;
                sessionOfferTitle.textContent = 'Tutor session request';
                sessionOfferDescription.textContent =
                    `${conversation.peerName || 'Your tutor'} sent a session request for ${pendingOffer.subject || conversation.subject}. You can accept or decline here and continue chatting.`;
                sessionOfferActions.hidden = false;
                requestDispositionActions.hidden = true;
                if (modeChanged) setSessionOfferStatus('');
                sessionOffer.querySelectorAll('button').forEach(button => { button.disabled = false; });
                sessionOffer.hidden = false;
                return;
            }

            const acceptedInConversation = sessions.find(session =>
                Number(session.conversation_id) === conversationId
                && session.session_status === 'confirmed'
                && session.current_participant_role === 'tutee'
                && session.learning_request_status === 'matched'
                && session.learning_request_id);
            const latestAccepted = acceptedInConversation && sessions
                .filter(session =>
                    String(session.learning_request_id) === String(acceptedInConversation.learning_request_id)
                    && session.session_status === 'confirmed'
                    && session.current_participant_role === 'tutee'
                    && session.learning_request_status === 'matched')
                .sort((left, right) => Date.parse(right.created_at) - Date.parse(left.created_at))[0];
            if (latestAccepted && Number(latestAccepted.conversation_id) === conversationId) {
                const sessionId = String(latestAccepted.id);
                const requestId = String(latestAccepted.learning_request_id);
                const modeChanged = sessionOffer.dataset.mode !== 'disposition'
                    || sessionOffer.dataset.sessionId !== sessionId;
                sessionOffer.dataset.mode = 'disposition';
                sessionOffer.dataset.sessionId = sessionId;
                sessionOffer.dataset.requestId = requestId;
                sessionOfferTitle.textContent = 'Session accepted';
                sessionOfferDescription.textContent =
                    `Choose whether to archive this request, keep it open for more tutor offers, or remove it from discovery. Your chat stays available.`;
                sessionOfferActions.hidden = true;
                requestDispositionActions.hidden = false;
                if (modeChanged) setSessionOfferStatus('');
                sessionOffer.querySelectorAll('button').forEach(button => { button.disabled = false; });
                sessionOffer.hidden = false;
                return;
            }

            hideSessionOffer();
        }

        async function refreshChatSessionOffer() {
            if (!sessionOffer) return;
            const conversationId = selectedConversationId;
            const request = ++sessionOfferRequest;
            if (!conversationId || activeChannel !== 'conversation') {
                hideSessionOffer();
                return;
            }
            try {
                const sessions = (await api('/sessions')).items || [];
                if (request !== sessionOfferRequest || selectedConversationId !== conversationId) return;
                renderChatSessionOffer(sessions, conversationId);
            } catch (error) {
                console.error('Unable to refresh this conversation’s session request:', error);
                if (request === sessionOfferRequest && !sessionOffer.hidden) {
                    setSessionOfferStatus(`Session request status could not be refreshed: ${error.message}`, true);
                }
            }
        }

        async function respondToSessionOffer(status) {
            const sessionId = Number(sessionOffer?.dataset.sessionId);
            if (!sessionOffer || sessionOffer.dataset.mode !== 'offer'
                || !Number.isSafeInteger(sessionId) || sessionId <= 0
                || !['confirmed', 'cancelled'].includes(status)) return;
            const buttons = sessionOffer.querySelectorAll('button');
            buttons.forEach(button => { button.disabled = true; });
            setSessionOfferStatus(status === 'confirmed' ? 'Accepting session…' : 'Declining session…');
            try {
                await api(`/sessions/${sessionId}`, {
                    method: 'PATCH',
                    body: JSON.stringify({ status })
                });
                setSessionOfferStatus(status === 'confirmed' ? 'Session accepted.' : 'Session declined.');
                void loadConversationList();
                await refreshChatSessionOffer();
            } catch (error) {
                setSessionOfferStatus(error.message, true);
                buttons.forEach(button => { button.disabled = false; });
            }
        }

        async function setChatRequestDisposition(disposition) {
            const requestId = Number(sessionOffer?.dataset.requestId);
            if (!sessionOffer || sessionOffer.dataset.mode !== 'disposition'
                || !Number.isSafeInteger(requestId) || requestId <= 0
                || !['archive', 'keep', 'delete'].includes(disposition)) return;
            const buttons = sessionOffer.querySelectorAll('button');
            buttons.forEach(button => { button.disabled = true; });
            setSessionOfferStatus('Updating your learning request…');
            try {
                await api(`/learning-requests/${requestId}/disposition`, {
                    method: 'POST',
                    body: JSON.stringify({ disposition })
                });
                setSessionOfferStatus('Learning request updated.');
                void loadConversationList();
                await refreshChatSessionOffer();
            } catch (error) {
                setSessionOfferStatus(error.message, true);
                buttons.forEach(button => { button.disabled = false; });
            }
        }

        sessionOffer?.addEventListener('click', event => {
            const target = event.target instanceof Element ? event.target : null;
            const sessionAction = target?.closest('[data-chat-session-request-action]');
            if (sessionAction) {
                event.preventDefault();
                void respondToSessionOffer(
                    sessionAction.dataset.chatSessionRequestAction === 'confirm' ? 'confirmed' : 'cancelled');
                return;
            }
            const disposition = target?.closest('[data-chat-request-disposition]');
            if (disposition) {
                event.preventDefault();
                void setChatRequestDisposition(disposition.dataset.chatRequestDisposition);
            }
        });

        async function openConversation(conversationId) {
            const conversation = conversations.get(conversationId);
            if (!conversation) return;
            stopTyping();
            closeSenderMenus();
            selectedConversationId = conversationId;
            activeChannel = 'conversation';
            selectionEmpty.hidden = true;
            thread.hidden = false;
            workspace.dataset.chatOpen = 'true';
            delete workspace.dataset.announcementOpen;
            const isDirect = conversation.sessionStatus === 'direct';
            workspace.querySelector('.message-session-context').hidden = isDirect;
            setQuickRepliesOpen(false);
            setSendOptionsOpen(false);
            announcementNote.hidden = true;
            form.hidden = false;
            setStatus(pendingSend?.conversationId === conversationId ? 'Sending…' : '');
            typingIndicator.hidden = true;
            typingLabel.textContent = '';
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
                isDirect ? 'Direct message' : conversation.sessionStatus.replaceAll('_', ' ');

            composerClosed = !isDirect && (conversation.sessionStatus === 'cancelled' || conversation.sessionStatus === 'no_show');
            applyMaintenanceState();
            if (composerClosed && maintenancePhase !== 'maintenance') {
                setStatus('This session is closed. Messages can still be read.');
            }

            renderList();
            void pollTyping();
            void refreshChatSessionOffer();
            try {
                await loadMessages(conversationId);
            } catch (error) {
                setError(error.message);
            }
        }

        async function openAnnouncements() {
            stopTyping();
            closeSenderMenus();
            selectedConversationId = null;
            sessionOfferRequest++;
            hideSessionOffer();
            activeChannel = 'announcements';
            selectionEmpty.hidden = true;
            thread.hidden = false;
            workspace.dataset.chatOpen = 'true';
            workspace.dataset.announcementOpen = 'true';
            workspace.querySelector('.message-session-context').hidden = true;
            setQuickRepliesOpen(false);
            setSendOptionsOpen(false);
            announcementNote.hidden = false;
            form.hidden = true;
            typingIndicator.hidden = true;
            typingLabel.textContent = '';
            setStatus('');
            workspace.querySelector('[data-message-subject]').textContent = 'System announcements';
            workspace.querySelector('[data-message-peer]').textContent = 'Official updates from PALs staff';
            workspace.querySelector('[data-message-peer-avatar]').textContent = '✦';
            workspace.querySelector('[data-message-session-status]').textContent = 'Read only';
            setError('');
            await loadAnnouncements();
        }

        async function loadConversationList() {
            try {
                const [result, profile] = await Promise.all([
                    api('/chat/conversations'),
                    api('/me')
                ]);
                const account = profile.account || profile;
                currentUserId = Number(account.id);
                currentUserRole = String(account.role || 'student');
                studentSearch.hidden = account.role !== 'tutor';
                conversations.clear();
                for (const conversation of result.items || []) {
                    conversations.set(Number(conversation.id), conversation);
                }
                setError('');
                renderList();
                let requestedConversationId = null;
                let requestedConversationWasInvalid = false;
                try {
                    const requestedConversation = sessionStorage.getItem('pals:openConversationId');
                    if (requestedConversation !== null) {
                        sessionStorage.removeItem('pals:openConversationId');
                        const parsedId = Number(requestedConversation);
                        if (Number.isSafeInteger(parsedId) && parsedId > 0 && conversations.has(parsedId)) {
                            requestedConversationId = parsedId;
                        } else {
                            requestedConversationWasInvalid = true;
                        }
                    }
                } catch (error) {
                    console.error('Unable to read the requested session conversation:', error);
                    setError('The selected session conversation could not be opened.');
                }
                if (requestedConversationId !== null) {
                    await openConversation(requestedConversationId);
                } else if (requestedConversationWasInvalid) {
                    setError('That session conversation is no longer available.');
                } else if (selectedConversationId && conversations.has(selectedConversationId)) {
                    await loadMessages(selectedConversationId);
                } else if (selectedConversationId) {
                    stopTyping();
                    selectedConversationId = null;
                    sessionOfferRequest++;
                    hideSessionOffer();
                    activeChannel = null;
                    thread.hidden = true;
                    selectionEmpty.hidden = false;
                    typingIndicator.hidden = true;
                    typingLabel.textContent = '';
                    delete workspace.dataset.chatOpen;
                    delete workspace.dataset.announcementOpen;
                }
                if (activeChannel === 'announcements') await loadAnnouncements();
            } catch (error) {
                emptyList.hidden = false;
                emptyList.textContent = 'Conversations could not be loaded.';
                setError(error.message);
            }
        }

        search.addEventListener('input', renderList);
        studentSearchInput?.addEventListener('input', () => {
            if (studentSearchTimer) window.clearTimeout(studentSearchTimer);
            const query = studentSearchInput.value.trim();
            if (query.length < 2) {
                studentSearchResults.replaceChildren();
                studentSearchEmpty.hidden = false;
                studentSearchEmpty.textContent = 'Search with at least 2 characters.';
                studentSearchRequest++;
                return;
            }
            studentSearchEmpty.hidden = false;
            studentSearchEmpty.textContent = 'Searching students…';
            studentSearchTimer = window.setTimeout(async () => {
                const request = ++studentSearchRequest;
                try {
                    const result = await api(`/chat/students?query=${encodeURIComponent(query)}`);
                    if (request !== studentSearchRequest) return;
                    studentSearchResults.replaceChildren();
                    for (const student of result.items || []) {
                        const button = document.createElement('button');
                        button.className = 'message-student-result';
                        button.type = 'button';
                        button.dataset.messageStudentId = String(student.id);
                        button.disabled = maintenancePhase === 'maintenance';
                        const name = document.createElement('span');
                        name.textContent = student.displayName || 'Student';
                        const action = document.createElement('small');
                        action.textContent = 'Message';
                        button.append(name, action);
                        studentSearchResults.append(button);
                    }
                    studentSearchEmpty.hidden = (result.items || []).length > 0;
                    studentSearchEmpty.textContent = 'No active students match that name.';
                } catch (error) {
                    if (request !== studentSearchRequest) return;
                    studentSearchResults.replaceChildren();
                    studentSearchEmpty.hidden = false;
                    studentSearchEmpty.textContent = error.message;
                }
            }, 250);
        });
        studentSearchResults?.addEventListener('click', async event => {
            const button = event.target.closest('[data-message-student-id]');
            if (!button) return;
            if (maintenancePhase === 'maintenance') return;
            button.disabled = true;
            setError('');
            try {
                const result = await api('/chat/direct-conversations', {
                    method: 'POST',
                    body: JSON.stringify({ studentUserId: Number(button.dataset.messageStudentId) })
                });
                await loadConversationList();
                await openConversation(Number(result.conversationId));
            } catch (error) {
                setError(error.message);
                button.disabled = false;
            }
        });
        workspace.querySelector('[data-message-announcements]').addEventListener('click', () => void openAnnouncements());
        workspace.querySelector('[data-message-back]').addEventListener('click', () => {
            stopTyping();
            closeSenderMenus();
            selectedConversationId = null;
            sessionOfferRequest++;
            hideSessionOffer();
            activeChannel = null;
            selectionEmpty.hidden = false;
            thread.hidden = true;
            typingIndicator.hidden = true;
            typingLabel.textContent = '';
            delete workspace.dataset.chatOpen;
            renderList();
        });
        workspace.querySelectorAll('[data-message-reply]').forEach(button => {
            button.addEventListener('click', () => {
                setQuickRepliesOpen(false);
                input.value = button.dataset.messageReply;
                input.dispatchEvent(new Event('input'));
                input.focus();
            });
        });
        messageList.addEventListener('click', handleMessageListClick);
        messageList.addEventListener('contextmenu', handleMessageContextMenu);
        messageList.addEventListener('keydown', handleMessageListKeydown);
        messageList.addEventListener('scroll', handleSenderMenuScroll, { passive: true });
        document.addEventListener('click', handleSenderMenuOutsideClick);
        window.addEventListener('resize', handleSenderMenuScroll);
        quickRepliesToggle.addEventListener('click', () => {
            setQuickRepliesOpen(quickReplies.hidden);
            setSendOptionsOpen(false);
        });
        sendOptionsToggle.addEventListener('click', () => {
            setSendOptionsOpen(sendOptionsMenu.hidden);
            setQuickRepliesOpen(false);
        });
        sendOnEnter.addEventListener('change', updateComposerHint);
        form.addEventListener('keydown', event => {
            if (event.key === 'Escape' && !sendOptionsMenu.hidden) {
                setSendOptionsOpen(false);
                sendOptionsToggle.focus();
            }
        });
        document.addEventListener('pointerdown', handleOutsideSendOptions);

        input.addEventListener('input', () => {
            count.textContent = `${input.value.length} / ${maxLength}`;
            sendButton.disabled = !input.value.trim() || input.disabled;
            input.style.height = 'auto';
            input.style.height = `${Math.min(input.scrollHeight, 160)}px`;
            noteTyping();
        });
        input.addEventListener('blur', stopTyping);
        input.addEventListener('keydown', event => {
            if (sendOnEnter.checked && event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
                event.preventDefault();
                if (!sendButton.disabled) form.requestSubmit();
            }
        });
        form.addEventListener('submit', async event => {
            event.preventDefault();
            const message = input.value.trim();
            if (maintenancePhase === 'maintenance'
                || !selectedConversationId
                || !message
                || message.length > maxLength
                || pendingSend) return;
            const conversationId = selectedConversationId;
            if (message !== pendingMessageText) {
                pendingClientMessageId = crypto.randomUUID();
                pendingMessageText = message;
            }
            pendingSend = {
                conversationId,
                clientMessageId: pendingClientMessageId,
                message,
                entry: null
            };
            sendButton.disabled = true;
            renderPendingMessage();
            setStatus('Sending…', false, null, pendingSend.entry);
            try {
                const sentMessage = await api(`/chat/conversations/${conversationId}/messages`, {
                    method: 'POST',
                    body: JSON.stringify({
                        clientMessageId: pendingClientMessageId,
                        message
                    })
                });
                if (selectedConversationId === conversationId && activeChannel === 'conversation') {
                    input.value = '';
                    input.dispatchEvent(new Event('input'));
                }
                pendingClientMessageId = null;
                pendingMessageText = null;
                pendingSend = null;
                sendButton.disabled = input.disabled || !input.value.trim();
                await loadConversationList();
                if (selectedConversationId === conversationId && activeChannel === 'conversation') {
                    setStatus('Message sent.', false, sentMessage.id);
                    input.focus();
                }
            } catch (error) {
                const stillViewingConversation =
                    selectedConversationId === conversationId && activeChannel === 'conversation';
                pendingSend?.entry?.remove();
                pendingSend = null;
                sendButton.disabled = input.disabled || !input.value.trim();
                if (stillViewingConversation) setStatus(error.message, true);
            }
        });

        const handleMaintenancePhase = event => {
            applyMaintenanceState(event.detail?.phase || 'none');
        };
        window.addEventListener('pals:maintenance-phase', handleMaintenancePhase);
        applyMaintenanceState();
        renderList();
        void loadConversationList();
        refreshTimer = window.setInterval(() => {
            void loadConversationList();
            void refreshChatSessionOffer();
        }, 15000);
        typingPollTimer = window.setInterval(() => void pollTyping(), 3000);

        return () => {
            stopTyping();
            sessionOfferRequest++;
            hideSessionOffer();
            document.removeEventListener('pointerdown', handleOutsideSendOptions);
            document.removeEventListener('click', handleSenderMenuOutsideClick);
            messageList.removeEventListener('click', handleMessageListClick);
            messageList.removeEventListener('contextmenu', handleMessageContextMenu);
            messageList.removeEventListener('keydown', handleMessageListKeydown);
            messageList.removeEventListener('scroll', handleSenderMenuScroll);
            window.removeEventListener('resize', handleSenderMenuScroll);
            window.removeEventListener('pals:maintenance-phase', handleMaintenancePhase);
            if (typingPollTimer) window.clearInterval(typingPollTimer);
            if (typingHeartbeatTimer) window.clearInterval(typingHeartbeatTimer);
            if (typingIdleTimer) window.clearTimeout(typingIdleTimer);
            if (studentSearchTimer) window.clearTimeout(studentSearchTimer);
            if (refreshTimer) {
                window.clearInterval(refreshTimer);
                refreshTimer = null;
            }
        };
    }

    window.addEventListener('pals:page-loaded', event => {
        if (cleanupCurrentMessages) {
            cleanupCurrentMessages();
            cleanupCurrentMessages = null;
        }
        if (refreshTimer) {
            window.clearInterval(refreshTimer);
            refreshTimer = null;
        }
        if (event.detail?.pageUrl === 'messages') {
            cleanupCurrentMessages = initializeMessages();
        }
    });
})();
