define([], function () {
    return function(view) {
        const id = 'f641aa10-433c-435d-bc86-211f80579602';
        const el = key => view.querySelector('#eb' + key);
        const groups = {
            '元数据': { TMDB_API_KEY:'TMDB API Key', TMDB_LANGUAGE:'搜索语言', TMDB_COUNTRIES:'优先地区', TVDB_API_KEY:'TheTVDB API Key（留空按 finale 分季）', TVDB_PIN:'订阅 PIN', FANART_API_KEY:'fanart.tv 项目 API Key（季海报，可选）', IMAGE_LANGUAGES:'图片语言顺序', HTTP_PROXY_URL:'HTTP 代理地址（可留空）', CACHE_TTL_HOURS:'缓存小时数' },
            '百炼共享连接': { DASHSCOPE_BASE_URL:'Base URL（以 /compatible-mode/v1 结尾）', DASHSCOPE_API_KEY:'API Key' },
            '翻译': { TRANSLATION_ENABLED:'启用翻译', TRANSLATION_PROVIDER:'协议（qwen-mt 或 openai）', TRANSLATION_MODEL:'翻译模型', TRANSLATION_MAX_CONCURRENCY:'翻译并发数' },
            '术语提取': { TERMINOLOGY_ENABLED:'启用自动提取', TERMINOLOGY_MODEL:'提取模型', TERMINOLOGY_AUTO_APPLY:'自动应用无冲突术语', TERMINOLOGY_PROMPT:'提取提示词', TERMINOLOGY_MAX_CONCURRENCY:'提取并发数' }
        };
        let config;
        const controls = {};
        for (const [title, fields] of Object.entries(groups)) {
            const heading = document.createElement('h2');
            heading.textContent = title;
            el('Fields').appendChild(heading);
            for (const [key, label] of Object.entries(fields)) {
                const box = /ENABLED|AUTO_APPLY/.test(key);
                const input = document.createElement('input');
                input.type = box ? 'checkbox' : /KEY|PIN|PROXY/.test(key) ? 'password' : /CONCURRENCY|HOURS/.test(key) ? 'number' : 'text';
                if(input.type === 'number') { input.min = 1; input.max = key.endsWith('HOURS') ? 8760 : 32; input.required = true; }
                input.style.cssText = box ? 'margin:1em' : 'display:block;width:95%;padding:.6em;margin:.4em 0 1em';
                const wrap = document.createElement('label');
                wrap.style.display = 'block';
                wrap.textContent = label;
                wrap.appendChild(input);
                el('Fields').appendChild(wrap);
                controls[key] = input;
            }
        }
        view.addEventListener('viewshow',async function(){
            config = await ApiClient.getPluginConfiguration(id);
            for(const [k,input] of Object.entries(controls)) {
                if(input.type==='checkbox') input.checked=!!config[k];
                else input.value=config[k] || '';
            }
        });
        el('Form').onsubmit=async function(event){
            event.preventDefault();
            for(const [k,input] of Object.entries(controls))
                config[k]=input.type==='checkbox'?input.checked:input.type==='number'?Number(input.value):input.value.trim();
            Dashboard.processPluginConfigurationUpdateResult(await ApiClient.updatePluginConfiguration(id,config));
        };
        async function request(action, series, text) {
            const result = await ApiClient.ajax({
                type:'POST', url:ApiClient.getUrl('EmbyBangumi/Admin'), contentType:'application/json', dataType:'json',
                data:JSON.stringify({Action:action, Series:series, Text:text, Language:el('Lang').value})
            });
            return result.Value;
        }
        function append(parent, tag, text, className) {
            const node = document.createElement(tag);
            node.textContent = text;
            node.className = className || '';
            parent.appendChild(node);
            return node;
        }
        function button(parent, label, click, primary) {
            const btn = append(parent, 'button', label, 'raised emby-button' + (primary ? ' button-submit' : ''));
            btn.type = 'button';
            btn.onclick = click;
            return btn;
        }
        function buttons(container, actions) {
            for (const [action, label] of Object.entries(actions)) {
                const btn = button(el(container), label, async () => {
                    const series = el('Series').value;
                    if (!/^\d+$/.test(series)) return alert('请填写数字 ID');
                    if (container === 'Tools' && !confirm(label + '？')) return;
                    btn.disabled = true;
                    el('Output').textContent = '请求中…';
                    try {
                        el('Output').textContent = await request(action, series, el('Text').value);
                    } catch {
                        el('Output').textContent = '请求失败，请检查管理员权限及服务器日志';
                    } finally { btn.disabled = false; }
                });
            }
        }
        buttons('Actions',{tmdb:'测试 TMDB',tvdb:'测试 TheTVDB',translate:'测试翻译',extract:'测试提取',preview:'预览映射'});
        buttons('Tools',{reset:'全部重新提取',metadata:'清理元数据与映射'});

        let current, data, dirty = false, browsingLocal = true;
        function tab(shows) {
            el('Settings').hidden = shows;
            el('Shows').hidden = !shows;
            el('SettingsTab').classList.toggle('button-submit', !shows);
            el('ShowsTab').classList.toggle('button-submit', shows);
        }
        tab(false);
        el('SettingsTab').onclick = () => tab(false);
        el('ShowsTab').onclick = () => {
            tab(true);
            if (!current && browsingLocal) browse('');
        };

        async function run(action, series, text, done) {
            if (el('Panel').disabled) return;
            el('Panel').disabled = true;
            const message = el(current ? 'Status' : 'Notice');
            message.textContent = '请求中…';
            try {
                const value = await request(action, series, text);
                if (value.startsWith('失败')) {
                    message.textContent = value;
                    return;
                }
                message.textContent = '';
                done(JSON.parse(value));
            } catch {
                message.textContent = '请求失败，请检查管理员权限、连接配置及服务器日志';
            } finally { el('Panel').disabled = false; }
        }
        function title(show) {
            if (show.id === '0') return '全局术语';
            const year = show.date && show.date.slice(0, 4);
            return [show.name, year, 'TMDB ' + show.id].filter(Boolean).join(' · ');
        }
        function browse(query) {
            browsingLocal = !query;
            el('Results').replaceChildren();
            el('ResultsTitle').textContent = query ? 'TMDB 搜索结果' : '已有术语的作品';
            run(query ? 'search' : 'shows', null, query, shows => {
                for (const show of shows) {
                    const row = append(el('Results'), 'div', '', 'ebRow ebLine');
                    const info = append(row, 'div', title(show), 'ebTitle');
                    if (show.original && show.original !== show.name) append(info, 'small', show.original);
                    if (!query) append(info, 'small', show.count + ' 条术语 · ' + show.pending + ' 条待确认');
                    button(row, '翻译术语管理', () => openShow(show));
                }
                if (!shows.length) el('Notice').textContent = query ? '未找到作品，请尝试原名或 TMDB ID。' : '暂无术语，请搜索作品。';
            });
        }
        el('Search').onsubmit = event => {
            event.preventDefault();
            const query = el('Query').value.trim();
            if (/^[1-9]\d*$/.test(query) && Number(query) <= 2147483647) openShow({id:query});
            else browse(query);
        };
        button(el('BrowseActions'), '已有术语的作品', () => {
            el('Query').value = '';
            browse('');
        });
        button(el('BrowseActions'), '全局术语', () => openShow({id:'0'}));
        function openShow(show) {
            run('list', show.id, null, result => {
                current = show;
                data = result;
                dirty = false;
                el('Browse').hidden = true;
                el('Editor').hidden = false;
                el('Title').textContent = title(show);
                el('Status').textContent = '';
                render();
            });
        }
        function discard() {
            return !dirty || confirm('放弃未保存的修改？');
        }
        button(el('Back'), '返回番剧', () => {
            if (!discard()) return;
            current = null;
            el('Editor').hidden = true;
            el('Browse').hidden = false;
            if (browsingLocal) browse('');
        });
        button(el('EditActions'), '保存术语', () => {
            const keys = new Set();
            for (const term of data.terms) {
                term.source = term.source.trim();
                term.target = term.target.trim();
                const key = term.language + ':' + term.source;
                if (!term.source || !term.target) return el('Status').textContent = '请填写原文和译名。';
                if (keys.has(key)) return el('Status').textContent = '原文重复，请合并同一语言的词条 ' + term.source;
                keys.add(key);
            }
            run('save', current.id, JSON.stringify(data), result => {
                data = result;
                dirty = false;
                render();
                el('Status').textContent = '已保存。刷新相关单集的元数据后生效。';
            });
        }, true);
        button(el('EditActions'), '新增术语', () => {
            data.terms.unshift({language:'ja', source:'', target:''});
            changed();
            render();
            el('Terms').querySelector('input').focus();
        });
        button(el('EditActions'), '重新读取', () => { if (discard()) openShow(current); });

        function changed() {
            dirty = true;
            el('Status').textContent = '有未保存的修改';
        }
        const languages = {ja:'日语', en:'英语'};
        function renderPending() {
            const pending = el('Pending');
            pending.replaceChildren();
            if (data.pending.length) append(pending, 'h3', '待确认 · ' + data.pending.length);
            data.pending.forEach((term, index) => {
                const row = append(pending, 'div', '', 'ebRow ebLine');
                const info = append(row, 'div', languages[term.language] + ' · ' + term.source + ' → ' + term.target, 'ebTitle');
                const existing = data.terms.find(t => t.language === term.language && t.source === term.source);
                if (existing) append(info, 'small', '当前译名 ' + existing.target);
                function remove() {
                    data.pending.splice(index, 1);
                    changed();
                    render();
                }
                button(row, existing ? '替换译名' : '采用', () => {
                    if (existing) existing.target = term.target;
                    else data.terms.unshift(term);
                    remove();
                });
                button(row, '忽略', remove);
            });
        }
        function render() {
            renderPending();
            el('Count').textContent = '已采用 · ' + data.terms.length;
            el('Terms').replaceChildren();
            data.terms.forEach((term, index) => {
                const row = append(el('Terms'), 'div', '', 'ebRow ebLine');
                const select = append(row, 'select', '');
                select.setAttribute('aria-label', '原文语言');
                for (const [key, label] of Object.entries(languages)) append(select, 'option', label).value = key;
                select.value = term.language;
                select.onchange = () => { term.language = select.value; changed(); render(); };
                for (const [key, label] of [['source','原文'], ['target','简中译名']]) {
                    const input = append(row, 'input', '');
                    input.placeholder = label;
                    input.setAttribute('aria-label', label);
                    input.value = term[key];
                    input.oninput = () => { term[key] = input.value; changed(); renderPending(); };
                }
                button(row, '删除', () => { data.terms.splice(index, 1); changed(); render(); });
            });
        }
    };
});
