(() => {
    const inlineTokens = /!\[[^\]\n]*\]\([^)\n]*\)|\[[^\]\n]*\]\([^)\n]*\)|`[^`\n]+`|\*\*\*[^*\n]+\*\*\*|___[^_\n]+___|\*\*[^*\n]+\*\*|__[^_\n]+__|~~[^~\n]+~~|\*[^*\n]+\*|_[^_\n]+_/g;

    const appendText = (nodes, value) => {
        if (!value) return;
        const previous = nodes.at(-1);
        if (previous?.type === 'text') previous.value += value;
        else nodes.push({ type: 'text', value });
    };

    const isEscaped = (source, index) => {
        let slashes = 0;
        for (let cursor = index - 1; cursor >= 0 && source[cursor] === '\\'; cursor--)
            slashes++;
        return slashes % 2 === 1;
    };

    const safeHref = destination => {
        try {
            const base = typeof location === 'undefined' ? 'https://pals.invalid/' : location.href;
            const url = new URL(destination.trim(), base);
            if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password)
                return null;
            return url.href;
        } catch {
            return null;
        }
    };

    function parseInline(source, depth = 0) {
        if (depth > 16) return [{ type: 'text', value: source }];

        const nodes = [];
        inlineTokens.lastIndex = 0;
        let cursor = 0;
        for (const match of source.matchAll(inlineTokens)) {
            const token = match[0];
            const index = match.index;
            appendText(nodes, source.slice(cursor, index));
            if (isEscaped(source, index)) {
                appendText(nodes, token);
                cursor = index + token.length;
                continue;
            }

            if (token.startsWith('![')) {
                appendText(nodes, token);
            } else if (token.startsWith('[')) {
                const link = token.match(/^\[([^\]]*)\]\(([^)]+)\)$/);
                const href = link && safeHref(link[2]);
                if (!link || !href) appendText(nodes, token);
                else nodes.push({ type: 'link', href, children: parseInline(link[1], depth + 1) });
            } else if (token.startsWith('`')) {
                nodes.push({ type: 'code', value: token.slice(1, -1) });
            } else if (token.startsWith('***') || token.startsWith('___')) {
                nodes.push({
                    type: 'strong',
                    children: [{
                        type: 'em',
                        children: parseInline(token.slice(3, -3), depth + 1)
                    }]
                });
            } else if (token.startsWith('**') || token.startsWith('__')) {
                nodes.push({ type: 'strong', children: parseInline(token.slice(2, -2), depth + 1) });
            } else if (token.startsWith('~~')) {
                nodes.push({ type: 'del', children: parseInline(token.slice(2, -2), depth + 1) });
            } else {
                nodes.push({ type: 'em', children: parseInline(token.slice(1, -1), depth + 1) });
            }
            cursor = index + token.length;
        }
        appendText(nodes, source.slice(cursor));
        return nodes;
    }

    const listMarker = line => {
        const unordered = line.match(/^ {0,3}[-+*]\s+(.+)$/);
        if (unordered) return { ordered: false, value: unordered[1] };
        const ordered = line.match(/^ {0,3}\d{1,9}[.)]\s+(.+)$/);
        return ordered ? { ordered: true, value: ordered[1] } : null;
    };

    const fenceMarker = line => line.match(/^ {0,3}(`{3,}|~{3,})/);
    const isRule = line => /^ {0,3}(?:(?:\*\s*){3,}|(?:-\s*){3,}|(?:_\s*){3,})$/.test(line);
    const splitTableCells = line => {
        const source = line.trim().replace(/^\|/, '').replace(/\|$/, '');
        const cells = [];
        let value = '';
        for (let index = 0; index < source.length; index++) {
            const character = source[index];
            if (character === '\\' && source[index + 1] === '|') {
                value += '|';
                index++;
                continue;
            }
            if (character === '|') {
                cells.push(value.trim());
                value = '';
                continue;
            }
            value += character;
        }
        cells.push(value.trim());
        return cells;
    };
    const tableAlignment = value => {
        if (!/^:?-{3,}:?$/.test(value)) return null;
        return value.startsWith(':') && value.endsWith(':')
            ? 'center'
            : value.endsWith(':') ? 'right' : 'left';
    };
    const isTableStart = (lines, index) => {
        if (!lines[index]?.includes('|') || !lines[index + 1]?.includes('|')) return false;
        const headers = splitTableCells(lines[index]);
        const alignments = splitTableCells(lines[index + 1]);
        return headers.length > 1
            && headers.length === alignments.length
            && alignments.every(value => tableAlignment(value) !== null);
    };

    const isBlockStart = line =>
        /^ {0,3}#{1,6}\s+/.test(line)
        || fenceMarker(line)
        || /^ {0,3}>/.test(line)
        || listMarker(line)
        || isRule(line);

    function parseBlocks(source, depth = 0) {
        if (depth > 8)
            return [{ type: 'paragraph', children: parseInline(source) }];

        const lines = source.replace(/\r\n?/g, '\n').split('\n');
        const blocks = [];
        let index = 0;

        while (index < lines.length) {
            const line = lines[index];
            if (!line.trim()) {
                index++;
                continue;
            }

            const fence = fenceMarker(line);
            if (fence) {
                const marker = fence[1];
                const code = [];
                index++;
                while (index < lines.length && !new RegExp(`^ {0,3}${marker[0]}{${marker.length},}\\s*$`).test(lines[index]))
                    code.push(lines[index++]);
                if (index < lines.length) index++;
                blocks.push({ type: 'codeBlock', value: code.join('\n') });
                continue;
            }

            if (isTableStart(lines, index)) {
                const headers = splitTableCells(lines[index]);
                const alignments = splitTableCells(lines[index + 1]).map(tableAlignment);
                const rows = [];
                index += 2;
                while (index < lines.length && lines[index].trim() && lines[index].includes('|')) {
                    const cells = splitTableCells(lines[index]);
                    rows.push(headers.map((_, cellIndex) => cells[cellIndex] || ''));
                    index++;
                }
                blocks.push({ type: 'table', headers, alignments, rows });
                continue;
            }

            const heading = line.match(/^ {0,3}(#{1,6})\s+(.+?)\s*#*\s*$/);
            if (heading) {
                blocks.push({ type: 'heading', level: heading[1].length, children: parseInline(heading[2]) });
                index++;
                continue;
            }

            if (isRule(line)) {
                blocks.push({ type: 'rule' });
                index++;
                continue;
            }

            if (/^ {0,3}>/.test(line)) {
                const quote = [];
                while (index < lines.length && /^ {0,3}>/.test(lines[index]))
                    quote.push(lines[index++].replace(/^ {0,3}> ?/, ''));
                blocks.push({
                    type: 'quote',
                    children: parseBlocks(quote.join('\n'), depth + 1)
                });
                continue;
            }

            const marker = listMarker(line);
            if (marker) {
                const items = [];
                while (index < lines.length) {
                    const item = listMarker(lines[index]);
                    if (!item || item.ordered !== marker.ordered) break;
                    items.push(parseInline(item.value));
                    index++;
                }
                blocks.push({ type: 'list', ordered: marker.ordered, items });
                continue;
            }

            const paragraph = [line];
            index++;
            while (index < lines.length
                && lines[index].trim()
                && !isBlockStart(lines[index])
                && !isTableStart(lines, index))
                paragraph.push(lines[index++]);
            blocks.push({ type: 'paragraph', children: parseInline(paragraph.join('\n')) });
        }

        return blocks;
    }

    const renderInline = (parent, nodes) => {
        for (const node of nodes) {
            if (node.type === 'text') {
                parent.append(document.createTextNode(node.value));
                continue;
            }
            const tag = {
                code: 'code',
                del: 'del',
                em: 'em',
                link: 'a',
                strong: 'strong'
            }[node.type];
            const element = document.createElement(tag);
            if (node.type === 'code') element.textContent = node.value;
            else {
                if (node.type === 'link') {
                    element.href = node.href;
                    element.target = '_blank';
                    element.rel = 'noopener noreferrer nofollow';
                }
                renderInline(element, node.children);
            }
            parent.append(element);
        }
    };

    const renderBlocks = (parent, blocks) => {
        for (const block of blocks) {
            if (block.type === 'rule') {
                parent.append(document.createElement('hr'));
                continue;
            }
            if (block.type === 'codeBlock') {
                const pre = document.createElement('pre');
                const code = document.createElement('code');
                code.textContent = block.value;
                pre.append(code);
                parent.append(pre);
                continue;
            }
            if (block.type === 'list') {
                const list = document.createElement(block.ordered ? 'ol' : 'ul');
                for (const item of block.items) {
                    const entry = document.createElement('li');
                    renderInline(entry, item);
                    list.append(entry);
                }
                parent.append(list);
                continue;
            }
            if (block.type === 'table') {
                const wrapper = document.createElement('div');
                wrapper.className = 'chat-markdown-table-wrap';
                const table = document.createElement('table');
                table.className = 'chat-markdown-table';
                const head = document.createElement('thead');
                const headerRow = document.createElement('tr');
                block.headers.forEach((value, index) => {
                    const cell = document.createElement('th');
                    cell.scope = 'col';
                    cell.dataset.align = block.alignments[index];
                    renderInline(cell, parseInline(value));
                    headerRow.append(cell);
                });
                head.append(headerRow);
                const body = document.createElement('tbody');
                for (const row of block.rows) {
                    const tableRow = document.createElement('tr');
                    row.forEach((value, index) => {
                        const cell = document.createElement('td');
                        cell.dataset.align = block.alignments[index];
                        renderInline(cell, parseInline(value));
                        tableRow.append(cell);
                    });
                    body.append(tableRow);
                }
                table.append(head, body);
                wrapper.append(table);
                parent.append(wrapper);
                continue;
            }
            if (block.type === 'quote') {
                const quote = document.createElement('blockquote');
                renderBlocks(quote, block.children);
                parent.append(quote);
                continue;
            }

            const element = document.createElement(
                block.type === 'heading' ? `h${block.level}` : 'p'
            );
            renderInline(element, block.children);
            parent.append(element);
        }
    };

    const api = Object.freeze({
        append(target, value) {
            const fragment = document.createDocumentFragment();
            renderBlocks(fragment, parseBlocks(String(value ?? '')));
            target.replaceChildren(fragment);
        },
        parse: parseBlocks
    });

    if (typeof window !== 'undefined') window.PalsMarkdown = api;
    if (typeof module !== 'undefined' && module.exports) module.exports = api;
})();
