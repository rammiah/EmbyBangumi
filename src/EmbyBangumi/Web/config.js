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
        let config, loaded;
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
        function buttons(container,actions){
            for(const [action,label] of Object.entries(actions)){
                const btn=document.createElement('button');
                btn.className='raised emby-button';
                btn.textContent=label;
                btn.onclick=async function(){
                    const series=el('Series').value;
                    if(action==='save' && series!==loaded) return alert('请先读取当前术语');
                    if(!/^\d+$/.test(series))return alert('请填写数字 ID');
                    if(/^(metadata|translations|reset|save)$/.test(action)&&!confirm(label+'？'))return;
                    btn.disabled=true;
                    el('Output').textContent='请求中…';
                    try {
                        const result=await ApiClient.ajax({type:'POST',url:ApiClient.getUrl('EmbyBangumi/Admin'),contentType:'application/json',dataType:'json',
                            data:JSON.stringify({Action:action, Series:series, Text:el(action==='save'?'Terms':'Text').value,Language:el('Lang').value})});
                        if(action==='list' && result.Value.startsWith('{')){
                            loaded=series;el('Terms').value=result.Value;el('Output').textContent='已读取 '+series;
                        }else el('Output').textContent=result.Value;
                    }catch(e){el('Output').textContent='请求失败，请检查管理员权限及服务器日志';}
                    finally{btn.disabled=false;}
                };
                el(container).appendChild(btn);
            }
        }
        buttons('Actions',{tmdb:'测试 TMDB',tvdb:'测试 TheTVDB',translate:'测试翻译',extract:'测试提取',preview:'预览映射'});
        buttons('Tools',{list:'读取术语',save:'保存术语',reset:'全部重新提取',metadata:'清理元数据与映射',translations:'清理翻译缓存'});
    };
});
