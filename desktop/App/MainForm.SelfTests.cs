using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace LocalTranslator;

/// <summary>
/// MainForm 的界面自检。
///
/// 这些方法原本和窗口逻辑写在同一个 3400 行的文件里，占了近一半篇幅。
/// 它们只在命令行带了 --test-* / --capture 时才跑，日常启动完全不经过，
/// 却和"窗口怎么起来"混在一起，读代码时要一路跳过千余行。
///
/// 用 partial 拆分而不是抽成独立类：这些方法要用 _web、Js()、Post()
/// 这些私有成员，抽出去就得把它们全改成 internal，反而放宽了封装。
/// partial 只是把同一个类分到两个文件，访问权限一点没变。
///
/// 新增自检请加在这里，不要加回 MainForm.cs。
/// </summary>
public sealed partial class MainForm
{
    /// <summary>
    /// 交互细节自检：按钮提示的命中范围、设置面板打开时的拖动与缩放能力。
    /// </summary>
    private async Task RunHintTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();

        async Task<string> Js(string js) => Unquote(await _web!.CoreWebView2.ExecuteScriptAsync(js));

        try
        {
            await Js("""
                // 在元素内按比例取点，检查该点最顶层元素是否属于这个元素
                window.__hit = (id, fx, fy) => {
                  const el = document.getElementById(id);
                  const r = el.getBoundingClientRect();
                  const x = r.left + r.width * fx;
                  const y = r.top + r.height * fy;
                  const top = document.elementFromPoint(x, y);
                  return {
                    hit: !!(top && (top === el || el.contains(top))),
                    topTag: top ? (top.id || top.className || top.tagName) : null,
                    x: Math.round(x), y: Math.round(y)
                  };
                };
                window.__hover = (id) => {
                  const el = document.getElementById(id);
                  el.dispatchEvent(new MouseEvent('mouseover', {bubbles:true}));
                };
                window.__tipInfo = () => {
                  const t = document.getElementById('tip');
                  const r = t.getBoundingClientRect();
                  const cs = getComputedStyle(t);
                  return {
                    shown: t.classList.contains('show'),
                    text: t.textContent,
                    opacity: cs.opacity,
                    rect: {x:Math.round(r.left), y:Math.round(r.top),
                           w:Math.round(r.width), h:Math.round(r.height)},
                    inViewport: r.left >= -1 && r.top >= -1 &&
                                r.right <= innerWidth + 1 && r.bottom <= innerHeight + 1
                  };
                };
                'ok'
                """);

            // 网格扫描按钮的命中区域，看清到底是整块还是只有一部分
            log.AppendLine("⓿ 命中区域网格: " + await Js("""
                JSON.stringify((()=>{
                  const el=document.getElementById('btnSettings');
                  const r=el.getBoundingClientRect();
                  const rows=[];
                  for(let iy=0; iy<7; iy++){
                    let line='';
                    for(let ix=0; ix<7; ix++){
                      const x=r.left+r.width*(ix+0.5)/7;
                      const y=r.top+r.height*(iy+0.5)/7;
                      const t=document.elementFromPoint(x,y);
                      line += (t && (t===el||el.contains(t))) ? '#' : '.';
                    }
                    rows.push(line);
                  }
                  return {rect:{x:+r.left.toFixed(2),y:+r.top.toFixed(2),
                                w:+r.width.toFixed(2),h:+r.height.toFixed(2)},
                          grid:rows};
                })())
                """));

            log.AppendLine("⓿ 角落被谁挡住: " + await Js("""
                JSON.stringify((()=>{
                  const el=document.getElementById('btnSettings');
                  const r=el.getBoundingClientRect();
                  const pts=[['左上',0.02,0.02],['右上',0.98,0.02],['左下',0.02,0.98],['右下',0.98,0.98]];
                  return pts.map(([n,fx,fy])=>{
                    const x=r.left+r.width*fx, y=r.top+r.height*fy;
                    const t=document.elementFromPoint(x,y);
                    return {n, x:Math.round(x), y:Math.round(y),
                            tag: t? (t.tagName+'.'+t.className) : null};
                  });
                })())
                """));

            log.AppendLine("⓪ 按钮实际尺寸: " + await Js("""
                JSON.stringify((()=>{
                  const el=document.getElementById('btnSettings');
                  const r=el.getBoundingClientRect();
                  const cs=getComputedStyle(el);
                  return {w:Math.round(r.width), h:Math.round(r.height),
                          x:Math.round(r.left), y:Math.round(r.top),
                          pad:cs.padding, border:cs.border, box:cs.boxSizing};
                })())
                """));

            // ---- 0. 真实鼠标悬停：按钮上/中/下三处都应弹出提示 ----
            // 用 SetCursorPos 真的移动系统鼠标，比合成事件更能反映实际手感
            await Js("""
                window.__at = (id, fy) => {
                  const el = document.getElementById(id);
                  const r = el.getBoundingClientRect();
                  return {x: r.left + r.width / 2, y: r.top + r.height * fy};
                };
                'ok'
                """);

            var origin = new Native.POINT();
            Native.ClientToScreen(Handle, ref origin);
            float sc = DpiScale;

            // 逐步移动鼠标。真实用户移动是连续的，瞬移（SetCursorPos 一次跨很远）
            // 时 WebView2 可能不补发 mouseout，会造成"提示不消失"的假象。
            async Task GlideTo(int tx, int ty, int steps = 12)
            {
                Native.GetCursorPos(out Native.POINT cur);
                int sx = cur.X, sy = cur.Y;
                for (int i = 1; i <= steps; i++)
                {
                    Native.SetCursorPos(
                        sx + (tx - sx) * i / steps,
                        sy + (ty - sy) * i / steps);
                    await Task.Delay(18);
                }
            }

            foreach (var (label, fy) in new[]
            {
                ("按钮上部", 0.12f), ("按钮中部", 0.5f), ("按钮下部", 0.88f),
            })
            {
                // 先把鼠标移出窗口，确保提示已收起
                await GlideTo(origin.X + 30, origin.Y + Height - 30);
                await GlideTo(origin.X - 160, origin.Y - 160);
                await Task.Delay(700);
                bool idleHidden = !(await Js("document.getElementById('tip').classList.contains('show')"))
                    .Contains("true");

                string posJson = await Js($"JSON.stringify(__at('btnSettings', {fy}))");
                using var pd = JsonDocument.Parse(posJson);
                double cx = pd.RootElement.GetProperty("x").GetDouble();
                double cy = pd.RootElement.GetProperty("y").GetDouble();

                await GlideTo(
                    origin.X + (int)Math.Round(cx * sc),
                    origin.Y + (int)Math.Round(cy * sc));
                await Task.Delay(800);

                string tip = await Js("JSON.stringify(__tipInfo())");
                bool shown = tip.Contains("\"shown\":true");
                log.AppendLine($"⓪ {label}: 移开时已收起={idleHidden}  悬停后显示={shown}  {tip}");
            }

            // 移开后应自动收起
            await GlideTo(origin.X + 30, origin.Y + Height - 30);
            await GlideTo(origin.X - 160, origin.Y - 160);
            await Task.Delay(800);
            string afterLeave = await Js("JSON.stringify(__tipInfo())");
            log.AppendLine("⓪ 移出窗口后: " + afterLeave);

            // ---- 1. 按钮四个角 + 中心，是否都算命中按钮 ----
            foreach (var id in new[] { "btnPin", "btnSettings", "btnHide" })
            {
                var parts = new List<string>();
                // 避开四角圆角（radius 7px），采四边中点 + 中心
                foreach (var (fx, fy, label) in new[]
                {
                    (0.5f, 0.12f, "上边"), (0.12f, 0.5f, "左边"),
                    (0.5f, 0.5f, "中心"),
                    (0.88f, 0.5f, "右边"), (0.5f, 0.88f, "下边"),
                })
                {
                    string r = await Js($"JSON.stringify(__hit('{id}', {fx}, {fy}))");
                    bool hit = r.Contains("\"hit\":true");
                    parts.Add($"{label}={(hit ? "是" : "否")}");
                }
                log.AppendLine($"① {id} 命中: " + string.Join("  ", parts));
            }

            // ---- 2. 悬停在按钮上，提示是否出现 ----
            await Js("__hover('btnSettings')");
            await Task.Delay(500);
            log.AppendLine("② 悬停设置按钮: " + await Js("JSON.stringify(__tipInfo())"));

            // 移到另一个按钮
            await Js("__hover('btnHide')");
            await Task.Delay(500);
            log.AppendLine("③ 悬停关闭按钮: " + await Js("JSON.stringify(__tipInfo())"));

            // ---- 3. 提示文案是否已从 title 迁移走（避免双提示） ----
            log.AppendLine("④ 残留原生 title: " + await Js(
                "JSON.stringify([...document.querySelectorAll('[title]')]" +
                ".map(e=>(e.id||e.className||e.tagName)+'='+e.getAttribute('title')))"));

            // ---- 4. 设置面板打开时，标题栏是否仍可点（可拖动） ----
            Post(new { type = "open-settings" });
            await Task.Delay(700);
            log.AppendLine("⑤ 设置打开-标题栏命中: " + await Js(
                "JSON.stringify({left:__hit('titlebar',0.3,0.5), " +
                "logo:__hit('titlebar',0.05,0.5)})"));

            // ---- 5. 设置面板打开时，缩放热区是否在最上层 ----
            log.AppendLine("⑥ 设置打开-缩放热区: " + await Js(
                "(()=>{" +
                "const r=document.querySelector('.rz-b');" +
                "const b=r.getBoundingClientRect();" +
                "const t=document.elementFromPoint(innerWidth/2, b.top+b.height/2);" +
                "return JSON.stringify({onTop: t===r || r.contains(t), tag: t?t.className:null});" +
                "})()"));

            // ---- 6. 设置面板顶部位置（应在标题栏下方） ----
            log.AppendLine("⑦ 设置面板位置: " + await Js(
                "(()=>{const s=document.getElementById('sheet');" +
                "const r=s.getBoundingClientRect();" +
                "const tb=document.getElementById('titlebar').getBoundingClientRect();" +
                "return JSON.stringify({sheetTop:Math.round(r.top), " +
                "titlebarBottom:Math.round(tb.bottom), " +
                "不遮挡: Math.round(r.top) >= Math.round(tb.bottom)});})()"));

            // ================= 翻译快捷键：文案一致性与真实行为 =================
            // ---- 8. 两处文案是否一致（按钮 vs 空状态） ----
            log.AppendLine("⑧ 文案: " + await Js("""
                (() => {
                  const btn = document.getElementById('btnTranslate');
                  const ph = document.querySelector('.ph-sub');
                  const caps = el => [...el.querySelectorAll('kbd')].map(k => k.textContent);
                  const btnKeys = caps(btn);
                  // 空状态里 +/- 号是文本节点，键帽是 kbd
                  const phKeys = [...ph.querySelectorAll('kbd')].map(k => k.textContent);
                  return JSON.stringify({
                    btnRaw: btn.innerText.replace(/\\s+/g, ' ').trim(),
                    btnKeys,
                    phRaw: ph.innerText.replace(/\\s+/g, ' ').trim(),
                    phKeys,
                    sameKeys: JSON.stringify(btnKeys) === JSON.stringify(phKeys),
                    // 是否还残留有歧义的 ↵ 符号
                    hasArrow: /↵/.test(btn.innerText + ph.innerText)
                  });
                })()
                """));

            // ---- 9. Ctrl+Enter 在任意焦点下都应生效 ----
            // 判据用两条：事件被 preventDefault（说明监听器接住了），
            // 以及输入为空时弹出"请先输入"提示（说明真的走到了 doTranslate）。
            // 故意让输入为空，这样不会真的发翻译请求、不消耗额度。
            await Js("document.getElementById('btnSettings').click()");
            await Task.Delay(600);

            // ExecuteScriptAsync 不会 await Promise（拿回来是 {}），
            // 所以拆两步：先派发事件并把结果存到 window，再取回来。
            async Task<string> FireCtrlEnter(string? focusSel)
            {
                string target = focusSel is null
                    ? "null"
                    : $"document.querySelector('{focusSel}')";

                await Js($$"""
                    (() => {
                      const i = document.getElementById('input');
                      i.value = '';
                      hideMsg();

                      // 等淡出动画结束，否则读到的是上一轮残留的提示
                      setTimeout(() => {
                        const focusEl = {{target}};
                        if (focusEl && focusEl.focus) focusEl.focus();

                        const ev = new KeyboardEvent('keydown', {
                          key: 'Enter', ctrlKey: true, bubbles: true, cancelable: true
                        });
                        document.dispatchEvent(ev);

                        const msg = document.getElementById('msg');
                        window.__keyTest = {
                          focus: focusEl
                            ? (focusEl.id || focusEl.className || focusEl.tagName)
                            : 'body',
                          prevented: ev.defaultPrevented,
                          toast: msg.classList.contains('show')
                                 ? document.getElementById('msgText').textContent : ''
                        };
                      }, 280);
                      return 'scheduled';
                    })()
                    """);

                await Task.Delay(620);   // 280 动画 + 事件处理
                return await Js("JSON.stringify(window.__keyTest || {})");
            }

            log.AppendLine("⑨ 焦点在标题栏按钮: " + await FireCtrlEnter("#btnSettings"));
            await Task.Delay(300);
            log.AppendLine("⑨ 焦点在结果区: " + await FireCtrlEnter("#result"));
            await Task.Delay(300);
            log.AppendLine("⑨ 焦点在语言下拉: " + await FireCtrlEnter("#selSrc"));
            await Task.Delay(300);

            // ---- 10. 设置面板打开时按 Ctrl+Enter 不应翻译 ----
            await Js("document.getElementById('btnSettings').click()");
            await Task.Delay(700);
            log.AppendLine("⑩ 设置面板打开时: " + await FireCtrlEnter(null));

            log.AppendLine("DONE");
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(dir, "hinttest.log"), log.ToString(),
            new UTF8Encoding(false));
        QuitApp();
    }

    /// <summary>
    /// 提示系统自检：检查 toast 的可见性、层级、自动消失，以及各种提示场景。
    /// </summary>
    private async Task RunToastTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();

        async Task<string> Js(string js) => Unquote(await _web!.CoreWebView2.ExecuteScriptAsync(js));

        await Js("""
            window.__setLang = (which, code) => {
              const el = document.getElementById(which === 'src' ? 'selSrc' : 'selTgt');
              el.value = code;
              el.dispatchEvent(new Event('change', {bubbles:true}));
            };
            'ok'
            """);

        const string probe = """
            (()=>{
              const m = document.getElementById('msg');
              const r = m.getBoundingClientRect();
              const cs = getComputedStyle(m);
              const cx = Math.round(r.left + r.width/2);
              const cy = Math.round(r.top + r.height/2);
              const top = document.elementFromPoint(cx, cy);
              return JSON.stringify({
                shown: m.classList.contains('show'),
                cls: m.className,
                text: document.getElementById('msgText').textContent,
                iconPresent: document.getElementById('msgIcon').innerHTML.length > 10,
                rect: {x:Math.round(r.left), y:Math.round(r.top),
                       w:Math.round(r.width), h:Math.round(r.height)},
                inViewport: r.top >= 0 && r.left >= 0 &&
                            r.bottom <= innerHeight + 1 && r.right <= innerWidth + 1,
                zIndex: cs.zIndex,
                position: cs.position,
                // 中心点上最顶层的元素是不是提示条自己 = 没被遮住
                onTop: !!(top && (top === m || m.contains(top))),
                topTag: top ? (top.id || top.className || top.tagName) : null,
                sheetOpen: document.getElementById('sheet').classList.contains('open'),
                vw: innerWidth, vh: innerHeight,
                right: Math.round(r.right), bottom: Math.round(r.bottom),
                overflowX: Math.round(r.right) > innerWidth + 1
              });
            })()
            """;

        try
        {
            // ---- 1. 主界面上的错误提示 ----
            await Js("showMsg('测试错误提示：API Key 无效', 'error')");
            await Task.Delay(400);
            log.AppendLine("① 主界面 error: " + await Js(probe));

            // ---- 2. 四种级别 ----
            foreach (var kind in new[] { "warn", "info", "ok" })
            {
                await Js($"showMsg('测试{kind}提示', '{kind}')");
                await Task.Delay(300);
                log.AppendLine($"② {kind}: " + await Js(probe));
            }

            // ---- 3. 长文本是否溢出 ----
            await Js("showMsg('这是一条很长的提示信息，用来检查在窄窗口下是否会自动换行，而不是撑破窗口或者被裁掉一部分内容，影响用户阅读', 'error')");
            await Task.Delay(400);
            log.AppendLine("③ 长文本: " + await Js(probe));

            // ---- 4. 自动消失 ----
            await Js("showMsg('这条会在 1.2 秒后自动消失', 'info', 1200)");
            await Task.Delay(500);
            string before = await Js("document.getElementById('msg').classList.contains('show')");
            await Task.Delay(1400);
            string after = await Js("document.getElementById('msg').classList.contains('show')");
            log.AppendLine($"④ 自动消失: 0.5s时={before}  1.9s时={after}");

            // ---- 5. 关键：设置面板打开时提示不能被盖住 ----
            Post(new { type = "open-settings" });
            await Task.Delay(700);
            await Js("showMsg('设置面板打开时的提示，应该仍然可见', 'warn')");
            await Task.Delay(400);
            log.AppendLine("⑤ 设置面板打开时: " + await Js(probe));

            // ---- 6. 手动关闭 ----
            await Js("document.getElementById('msgClose').click()");
            await Task.Delay(400);
            log.AppendLine("⑥ 点关闭后: " + await Js(probe));

            // ---- 7. 最小窗口下的提示 ----
            SetSizeExact((int)Math.Round(390 * DpiScale), (int)Math.Round(320 * DpiScale));
            await Task.Delay(400);
            await Js("showMsg('最小窗口下也应该完整显示这条提示', 'error')");
            await Task.Delay(400);
            log.AppendLine("⑦ 390x320: " + await Js(probe));

            // ---- 8. 真实场景：空文本点翻译 ----
            await Js("document.getElementById('btnSheetClose').click()");
            await Task.Delay(600);
            await Js("hideMsg()");
            await Task.Delay(300);
            await Js("document.getElementById('input').value=''");
            await Js("document.getElementById('btnTranslate').click()");
            await Task.Delay(500);
            log.AppendLine("⑧ 空文本点翻译: " + await Js(probe));

            // ---- 10. 真实场景：同语言互译 ----
            await Js("hideMsg()");
            await Js("__setLang('src','en'); __setLang('tgt','en')");
            await Js("document.getElementById('input').value='hello'");
            await Js("document.getElementById('input').dispatchEvent(new Event('input'))");
            await Task.Delay(300);
            await Js("document.getElementById('btnTranslate').click()");
            await Task.Delay(600);
            log.AppendLine("⑩ 同语言互译: " + await Js(probe));

            log.AppendLine("DONE");
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(dir, "toasttest.log"), log.ToString(),
            new UTF8Encoding(false));
        QuitApp();
    }

    /// <summary>
    /// 快捷键冲突检测自检：脚本驱动录制流程，检查可用/被占用两种情况的反馈。
    /// </summary>
    private async Task RunHotkeyTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();

        async Task<string> Js(string js) => Unquote(await _web!.CoreWebView2.ExecuteScriptAsync(js));

        try
        {
            Post(new { type = "open-settings" });
            await Task.Delay(700);

            // 页面里放辅助函数：模拟"点录制 → 按键"
            await Js("""
                window.__hk = {
                  press(mods, key){
                    const box = document.getElementById('hkBox');
                    box.click();
                    for (const m of mods) {
                      document.dispatchEvent(new KeyboardEvent('keydown',
                        {key: m, ctrlKey: mods.includes('Control'),
                         altKey: mods.includes('Alt'), shiftKey: mods.includes('Shift'),
                         metaKey: mods.includes('Meta'), bubbles:true, cancelable:true}));
                    }
                    document.dispatchEvent(new KeyboardEvent('keydown',
                      {key: key, ctrlKey: mods.includes('Control'),
                       altKey: mods.includes('Alt'), shiftKey: mods.includes('Shift'),
                       metaKey: mods.includes('Meta'), bubbles:true, cancelable:true}));
                  },
                  info(){
                    const box = document.getElementById('hkBox');
                    const hint = document.getElementById('hkHint');
                    const chips = [...document.querySelectorAll('#hkChips .hk-chip')]
                                    .map(c => c.textContent);
                    return JSON.stringify({
                      combo: box.textContent,
                      cls: box.className,
                      hint: hint.textContent,
                      chips: chips,
                      suggestVisible: document.getElementById('hkSuggest').style.display !== 'none',
                      saveDisabled: document.getElementById('btnSave').disabled
                    });
                  }
                };
                'ok'
                """);

            // ---- 0. 打开设置时，若热键有问题应自动滚到该区域 ----
            log.AppendLine("打开设置: " + await Js(
                "JSON.stringify({" +
                "scrollTop:Math.round(document.querySelector('.sheet-body').scrollTop)," +
                "hkInView:(()=>{const r=document.getElementById('hkBox').getBoundingClientRect();" +
                "return r.top>=0 && r.bottom<=innerHeight+1;})()," +
                "hkHint:document.getElementById('hkHint').textContent," +
                "hkClass:document.getElementById('hkBox').className})"));

            // ---- 1. 已确认当前的组合 ----
            log.AppendLine("初始: " + await Js("__hk.info()"));

            // ---- 2. 按一个被占用的组合（外部脚本已占 Ctrl+Alt+G）----
            await Js("__hk.press(['Control','Alt'], 'g')");
            await Task.Delay(1200);
            log.AppendLine("输入 Ctrl+Alt+G: " + await Js("__hk.info()"));

            // ---- 3. 按一个系统保留组合 ----
            await Js("__hk.press(['Meta'], 'e')");
            await Task.Delay(1200);
            log.AppendLine("输入 Win+E: " + await Js("__hk.info()"));

            // ---- 4. 按一个应该空闲的组合 ----
            await Js("__hk.press(['Control','Alt'], '9')");
            await Task.Delay(1200);
            log.AppendLine("输入 Ctrl+Alt+9: " + await Js("__hk.info()"));

            // ---- 5. 只按修饰键，应提示需要主键 ----
            await Js("__hk.press([], 'Control')");
            await Task.Delay(600);
            log.AppendLine("只按 Ctrl: " + await Js("__hk.info()"));

            // ---- 6. 点推荐 chip，看是否能自动换成可用组合 ----
            await Js("__hk.press(['Control','Alt'], 'g')");
            await Task.Delay(1000);
            string clicked = await Js(
                "(()=>{const c=document.querySelector('#hkChips .hk-chip');" +
                "if(!c) return 'no-chip'; c.click(); return c.textContent;})()");
            await Task.Delay(1200);
            log.AppendLine($"点推荐({clicked}): " + await Js("__hk.info()"));

            // ---- 7. 保存，确认新热键真的注册成功 ----
            await Js("document.getElementById('btnSave').click()");
            await Task.Delay(1200);
            log.AppendLine($"保存后 -> 配置: {_cfg.Hotkey}  注册成功: {_hotkeyOk}  " +
                           $"失败原因: {(_hotkeyReason.Length == 0 ? "无" : _hotkeyReason)}");

            // ---- 8. 保存后再打开设置，看状态是否回显正确 ----
            Post(new { type = "open-settings" });
            await Task.Delay(800);
            log.AppendLine("重开设置: " + await Js("__hk.info()"));

            log.AppendLine("DONE");
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(dir, "hotkeytest.log"), log.ToString(),
            new UTF8Encoding(false));
        QuitApp();
    }

    /// <summary>
    /// 界面交互自检：用脚本驱动真实控件（选语言、点翻译、点朗读），
    /// 验证前端逻辑与后端的整条链路。
    /// </summary>
    private async Task RunUiTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();

        async Task<string> Js(string js)
        {
            string raw = await _web!.CoreWebView2.ExecuteScriptAsync(js);
            return Unquote(raw);
        }

        // 在页面里放一组测试辅助函数，避免每次都写长脚本
        await Js("""
            window.__t = {
              setText(t){
                const el = document.getElementById('input');
                el.value = t;
                el.dispatchEvent(new Event('input', {bubbles:true}));
              },
              setLang(which, code){
                const el = document.getElementById(which === 'src' ? 'selSrc' : 'selTgt');
                el.value = code;
                el.dispatchEvent(new Event('change', {bubbles:true}));
              },
              translate(){ document.getElementById('btnTranslate').click(); },
              swap(){ document.getElementById('btnSwap').click(); },
              state(){
                return {
                  busy: document.getElementById('btnTranslate').disabled,
                  hasResult: document.getElementById('result').classList.contains('has'),
                  result: document.getElementById('resultText').textContent,
                  msg: document.getElementById('msg').classList.contains('show')
                        ? document.getElementById('msgText').textContent : '',
                  src: document.getElementById('selSrc').value,
                  tgt: document.getElementById('selTgt').value,
                  autoLabel: document.querySelector('#selSrc option[value=auto]').textContent
                };
              }
            };
            'ok'
            """);

        // 等翻译结束
        async Task<bool> WaitIdle(int timeoutMs = 15000)
        {
            for (int i = 0; i < timeoutMs / 100; i++)
            {
                string st = await Js("JSON.stringify({b:document.getElementById('btnTranslate').disabled})");
                if (st.Contains("\"b\":false")) return true;
                await Task.Delay(100);
            }
            return false;
        }

        try
        {
            Post(new { type = "debug-close-settings" });
            await Task.Delay(300);

            // ---- 1. 中文 → 日语（自动识别源语言） ----
            await Js("__t.setText('今天下午三点开会，请提前准备材料。')");
            await Task.Delay(250);
            log.AppendLine("识别提示: " + await Js("__t.state().autoLabel"));

            await Js("__t.setLang('src','auto'); __t.setLang('tgt','ja');");
            await Task.Delay(200);
            await Js("__t.translate()");
            await WaitIdle();
            log.AppendLine("① 中文→日语: " + await Js("JSON.stringify(__t.state())"));

            // ---- 2. 换目标语言为法语 ----
            await Js("__t.setLang('tgt','fr')");
            await Task.Delay(200);
            await Js("__t.translate()");
            await WaitIdle();
            log.AppendLine("② 中文→法语: " + await Js("JSON.stringify(__t.state())"));

            // ---- 3. 交换语言 ----
            await Js("__t.swap()");
            await Task.Delay(300);
            log.AppendLine("③ 点交换: " + await Js("JSON.stringify(__t.state())"));

            // ---- 4. 中文 → 英文 ----
            await Js("__t.setLang('src','auto'); __t.setLang('tgt','en');");
            await Js("__t.setText('你好，世界。')");
            await Task.Delay(250);
            await Js("__t.translate()");
            await WaitIdle();
            log.AppendLine("④ 中文→英文: " + await Js("JSON.stringify(__t.state())"));

            // ---- 5. 长文本 + 多语言抽查 ----
            string longText = "人工智能正在改变我们的工作方式。" +
                              "它可以帮助人们处理重复性任务，但同时也带来了新的挑战。";
            await Js($"__t.setText({JsonSerializer.Serialize(longText)})");
            await Js("__t.setLang('tgt','de')");
            await Task.Delay(250);
            await Js("__t.translate()");
            await WaitIdle(25000);
            log.AppendLine("⑤ 中文→德语: " + await Js("JSON.stringify(__t.state())"));

            log.AppendLine("DONE");
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(dir, "uitest.log"), log.ToString(),
            new UTF8Encoding(false));
        QuitApp();
    }

    /// <summary>
    /// 「只填 Key」链路自检：输入 → 自动识别 → 保存，逐段截屏并记录状态。
    ///
    /// 这条链路是异步的（防抖 → 探测 → 回包 → 再保存），肉眼很难确认
    /// "按钮为什么是灰的""迟到的回包有没有盖掉新结论"，所以用脚本跑一遍。
    /// 依赖一个本地 mock 服务（见 mock_provider.py）。
    /// </summary>
    private async Task RunDetectTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();

        async Task<string> Js(string js) => Unquote(await _web!.CoreWebView2.ExecuteScriptAsync(js));

        async Task Shot(string name)
        {
            await using var fs = File.Create(Path.Combine(dir, name + ".png"));
            await _web!.CoreWebView2.CapturePreviewAsync(
                CoreWebView2CapturePreviewImageFormat.Png, fs);
        }

        async Task<string> State() => await Js("JSON.stringify(window.__conn())");

        try
        {
            Post(new { type = "open-settings" });
            await Task.Delay(900);

            await Js("""
                window.__conn = () => {
                  const box = document.getElementById('connBox');
                  return {
                    state: box.dataset.state,
                    main: document.getElementById('connMain').textContent,
                    sub: document.getElementById('connSub').textContent,
                    saveDisabled: document.getElementById('btnSave').disabled,
                    sheetOpen: document.getElementById('sheet').classList.contains('open'),
                    toast: document.getElementById('msg').classList.contains('show')
                             ? document.getElementById('msgText').textContent : ''
                  };
                };
                window.__typeKey = (v) => {
                  const el = document.getElementById('cfgKey');
                  el.value = v;
                  el.dispatchEvent(new Event('input', { bubbles: true }));
                };
                // 排版体检：状态框的文字是否被裁、和上下元素是否重叠、
                // 底部按钮是否仍在可视区（设置面板是滚动容器，容易压到按钮上）
                window.__layout = () => {
                  const r = (id) => {
                    const el = document.getElementById(id);
                    if (!el) return null;
                    const b = el.getBoundingClientRect();
                    return {
                      x: Math.round(b.left), y: Math.round(b.top),
                      w: Math.round(b.width), h: Math.round(b.height),
                      clipX: el.scrollWidth > el.clientWidth + 1,
                      clipY: el.scrollHeight > el.clientHeight + 1,
                      fs: getComputedStyle(el).fontSize
                    };
                  };
                  const box = r('connBox'), foot = r('btnSave'), body = document.querySelector('.sheet-body');
                  const bb = body.getBoundingClientRect();
                  return {
                    conn: box, main: r('connMain'), sub: r('connSub'),
                    save: foot, subVisible: document.getElementById('connSub').style.display !== 'none',
                    bodyScrolls: body.scrollHeight > body.clientHeight + 1,
                    bodyRect: {x: Math.round(bb.left), y: Math.round(bb.top),
                               w: Math.round(bb.width), h: Math.round(bb.height)},
                    connInsideBody: box.y >= bb.top - 1 && box.y + box.h <= bb.bottom + 1,
                    vw: innerWidth, vh: innerHeight
                  };
                };
                'ok'
                """);

            log.AppendLine("① 打开面板（已保存 Key）: " + await State());
            log.AppendLine("   排版(初始): " + await Js("JSON.stringify(window.__layout())"));
            await Shot("1-idle");

            // ---- 无 Key ----
            await Js("window.__typeKey('')");
            await Task.Delay(300);
            log.AppendLine("② 清空 Key: " + await State());

            // ---- 明显无效的 Key ----
            await Js("window.__typeKey('bad-key-1234567890')");
            await Task.Delay(600);
            log.AppendLine("③ 输入后（应进入识别中）: " + await State());
            await Shot("2-busy");

            // 等探测跑完：要并发问好几家，留足时间
            for (int i = 0; i < 70; i++)
            {
                await Task.Delay(500);
                if (!(await State()).Contains("\"state\":\"busy\"", StringComparison.Ordinal)) break;
            }
            log.AppendLine("④ 无效 Key 结论: " + await State());
            log.AppendLine("   排版(失败态): " + await Js("JSON.stringify(window.__layout())"));
            await Shot("3-bad");

            // ---- 有效的 Key（mock 服务）----
            await Js("window.__typeKey('good-key-1234567890')");
            await Task.Delay(700);
            for (int i = 0; i < 70; i++)
            {
                await Task.Delay(500);
                string s = await State();
                if (!s.Contains("\"state\":\"busy\"", StringComparison.Ordinal) &&
                    !s.Contains("\"state\":\"idle\"", StringComparison.Ordinal)) break;
            }
            log.AppendLine("⑤ 有效 Key 结论: " + await State());
            log.AppendLine("   排版(成功态): " + await Js("JSON.stringify(window.__layout())"));
            await Shot("4-ok");

            // ---- 保存 ----
            await Js("document.getElementById('btnSave').click()");
            await Task.Delay(400);
            log.AppendLine("⑥ 保存中: " + await State());
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(400);
                string s = await State();
                if (s.Contains("\"sheetOpen\":false")) break;
            }
            log.AppendLine("⑦ 保存后: " + await State());
            log.AppendLine("   落盘配置: " + ConfigStore.ConfigPath + " → "
                + (_cfg.Model + " / " + _cfg.ApiUrl));
            await Shot("5-saved");

            log.AppendLine("DONE");
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(dir, "detecttest.log"), log.ToString(),
            new UTF8Encoding(false));
        QuitApp();
    }

    /// <summary>
    /// 翻译历史自检：从「翻译一次」到「点回填」的完整链路。
    ///
    /// 重点是三类容易出错的地方：
    ///   1. 记录有没有真的落盘（而不是只在内存里显示一下）
    ///   2. 重复翻译同一段会不会堆出多条一样的
    ///   3. 点回填后，编辑区、结果区、语言三个下拉框是否都对上了
    /// </summary>
    private async Task RunHistoryTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();

        async Task<string> Js(string js) => Unquote(await _web!.CoreWebView2.ExecuteScriptAsync(js));

        async Task Shot(string name)
        {
            await using var fs = File.Create(Path.Combine(dir, name + ".png"));
            await _web!.CoreWebView2.CapturePreviewAsync(
                CoreWebView2CapturePreviewImageFormat.Png, fs);
        }

        try
        {
            // 自检不污染真实历史：先备份，跑完还原
            string backup = ConfigStore.HistoryPath + ".selftest.bak";
            bool hadHistory = File.Exists(ConfigStore.HistoryPath);
            if (hadHistory) File.Copy(ConfigStore.HistoryPath, backup, overwrite: true);

            HistoryStore.Clear();
            PostHistory();
            await Task.Delay(500);

            await Js("""
                window.__hist = () => {
                  const body = document.getElementById('histBody');
                  const items = [...body.querySelectorAll('.hist-item')];
                  return {
                    open: document.getElementById('hist').classList.contains('open'),
                    count: items.length,
                    badge: document.getElementById('histCount').textContent,
                    langs: items.map(i => i.querySelector('.hist-lang').textContent),
                    times: items.map(i => i.querySelector('.hist-time').textContent),
                    srcs: items.map(i => i.querySelector('.hist-src').textContent),
                    emptyShown: !!body.querySelector('.hist-empty'),
                    inputVal: document.getElementById('input').value,
                    resultVal: document.getElementById('resultText').textContent,
                    srcSel: document.getElementById('selSrc').value,
                    tgtSel: document.getElementById('selTgt').value
                  };
                };
                'ok'
                """);

            // ---- 1. 空状态 ----
            await Js("document.getElementById('btnHistory').click()");
            await Task.Delay(600);
            log.AppendLine("① 空历史: " + await Js("JSON.stringify(window.__hist())"));
            await Shot("1-empty");

            // ---- 2. 翻一次，看是否记录 ----
            await Js("document.getElementById('btnHistClose').click()");
            await Task.Delay(400);

            await Js("""
                document.getElementById('input').value = '人工智能正在改变我们的工作方式。';
                document.getElementById('input').dispatchEvent(new Event('input', {bubbles:true}));
                'ok'
                """);
            await Js("document.getElementById('btnTranslate').click()");

            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(500);
                if (await Js("document.getElementById('btnTranslate').disabled") == "false") break;
            }

            log.AppendLine("② 翻译结果: " + await Js(
                "JSON.stringify({result: document.getElementById('resultText').textContent})"));
            log.AppendLine("   落盘条数: " + HistoryStore.Load().Count);

            await Js("document.getElementById('btnHistory').click()");
            await Task.Delay(700);
            log.AppendLine("③ 历史列表: " + await Js("JSON.stringify(window.__hist())"));
            await Shot("2-one");

            // ---- 3. 点回填 ----
            await Js("document.querySelector('.hist-item').click()");
            await Task.Delay(500);
            log.AppendLine("④ 回填后: " + await Js("JSON.stringify(window.__hist())"));
            await Shot("3-restored");

            // ---- 4. 同内容再翻一次，应当去重 ----
            int before = HistoryStore.Load().Count;
            await Js("document.getElementById('btnTranslate').click()");
            await Task.Delay(3500);
            int after = HistoryStore.Load().Count;
            log.AppendLine($"⑤ 重复翻译去重: {before} 条 → {after} 条 "
                + (after == before ? "（正确，未新增）" : "（异常，多了一条）"));

            // ---- 5. 删除单条 ----
            await Js("document.getElementById('btnHistory').click()");
            await Task.Delay(700);
            await Js("""
                (() => {
                  const b = document.querySelector('.hist-item .hist-del');
                  if (b) b.click(); else document.querySelector('.hist-item').click();
                  return 'ok';
                })()
                """);
            await Task.Delay(800);
            log.AppendLine("⑥ 删除后: " + await Js("JSON.stringify(window.__hist())")
                + " / 落盘 " + HistoryStore.Load().Count + " 条");

            // ---- 6. 设置面板的存储项 ----
            await Js("document.getElementById('btnHistClose').click()");
            await Task.Delay(300);
            await Js("document.getElementById('btnSettings').click()");
            await Task.Delay(800);
            log.AppendLine("⑦ 存储设置: " + await Js("""
                JSON.stringify({
                  dataDir: document.getElementById('dataDirText').textContent,
                  installDir: document.getElementById('installDirText').textContent,
                  note: document.getElementById('dataDirNote').textContent,
                  histSwitch: document.getElementById('cfgHistory').checked,
                  dirBox: (() => {
                    const b = document.getElementById('dataDirBox');
                    return { clientW: b.clientWidth, scrollW: b.scrollWidth,
                             textLen: document.getElementById('dataDirText').textContent.length };
                  })(),
                  bodyScrolls: (() => {
                    const b = document.querySelector('#sheet .sheet-body');
                    return b.scrollHeight > b.clientHeight + 1;
                  })()
                })
                """));
            await Shot("4-settings");

            // 存储设置在最下面，滚到底再截一张，确认没被挤出可视区
            await Js("""
                const b = document.querySelector('#sheet .sheet-body');
                b.scrollTop = b.scrollHeight;
                'ok'
                """);
            await Task.Delay(400);
            await Shot("5-settings-bottom");

            // ---- 7. 最小窗口下的可用性 ----
            // 小工具常被缩到最小用，两个新面板都得在这个尺寸下还能操作
            SetSizeExact((int)Math.Round(390 * DpiScale), (int)Math.Round(320 * DpiScale));
            await Task.Delay(700);

            log.AppendLine("⑧ 最小窗口设置面板: " + await Js("""
                (() => {
                  const body = document.querySelector('#sheet .sheet-body');
                  const b = body.getBoundingClientRect();
                  const last = document.getElementById('installDirBox').getBoundingClientRect();
                  const foot = document.querySelector('#sheet .sheet-foot').getBoundingClientRect();
                  body.scrollTop = body.scrollHeight;
                  const lastAfter = document.getElementById('installDirBox').getBoundingClientRect();
                  return JSON.stringify({
                    vw: innerWidth, vh: innerHeight,
                    bodyH: Math.round(b.height),
                    footVisible: foot.top >= b.top - 1 && foot.bottom <= innerHeight + 1,
                    lastReachable: lastAfter.top >= b.top - 1 && lastAfter.bottom <= b.bottom + 1,
                    bodyScrolls: body.scrollHeight > body.clientHeight + 1
                  });
                })()
                """));
            await Shot("6-min-settings");

            await Js("document.getElementById('btnSheetCancel').click()");
            await Task.Delay(400);
            await Js("document.getElementById('btnHistory').click()");
            await Task.Delay(800);

            log.AppendLine("⑨ 最小窗口历史面板: " + await Js("""
                (() => {
                  const p = document.getElementById('hist');
                  const head = p.querySelector('.hist-head').getBoundingClientRect();
                  const body = document.getElementById('histBody').getBoundingClientRect();
                  const foot = p.querySelector('.sheet-foot').getBoundingClientRect();
                  const pr = p.getBoundingClientRect();
                  const inside = (r) => r.top >= pr.top - 1 && r.bottom <= pr.bottom + 1;
                  return JSON.stringify({
                    vw: innerWidth, vh: innerHeight,
                    panelH: Math.round(pr.height),
                    headVisible: inside(head),
                    bodyH: Math.round(body.height),
                    footVisible: inside(foot),
                    listUsable: body.height > 40
                  });
                })()
                """));
            await Shot("7-min-history");

            log.AppendLine("DONE");

            // 还原
            HistoryStore.Clear();
            if (hadHistory && File.Exists(backup))
            {
                File.Copy(backup, ConfigStore.HistoryPath, overwrite: true);
                File.Delete(backup);
            }
            else if (File.Exists(ConfigStore.HistoryPath))
            {
                // 原本就没有历史文件，别留一个空的在那儿
                File.Delete(ConfigStore.HistoryPath);
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(dir, "historytest.log"), log.ToString(),
            new UTF8Encoding(false));
        QuitApp();
    }

    /// <summary>
    /// 多尺寸布局自检：依次把窗口调到各种尺寸和长宽比，
    /// 记录关键元素是否完整可见、是否溢出，各存一张预览图。
    /// </summary>
    private async Task RunSizeTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);

        (int w, int h)[] sizes =
        {
            (390, 320),   // 最小
            (480, 448),   // 默认
            (620, 380),   // 扁宽
            (820, 520),   // 中等
            (430, 720),   // 竖长
            (1120, 760),  // 大窗
        };

        const string probeJs = """
        (() => {
          const vw = innerWidth, vh = innerHeight;
          const sels = ['.titlebar', 'main', '.dirbar', '#input', '.actions',
                        '#btnTranslate', '#btnClear', '#result', '.sheet', '.sheet-body'];
          const els = {};
          for (const s of sels) {
            const el = document.querySelector(s);
            if (!el) { els[s] = null; continue; }
            const r = el.getBoundingClientRect();
            els[s] = {
              w: Math.round(r.width), h: Math.round(r.height),
              x: Math.round(r.x), y: Math.round(r.y),
              right: Math.round(r.right), bottom: Math.round(r.bottom),
              inView: r.x >= -1 && r.y >= -1 && r.right <= vw + 1 && r.bottom <= vh + 1,
              sized: r.width > 1 && r.height > 1
            };
          }
          return JSON.stringify({
            vw, vh, dpr: devicePixelRatio,
            overflowX: document.documentElement.scrollWidth > vw,
            overflowY: document.documentElement.scrollHeight > vh,
            els
          });
        })()
        """;

        try
        {
            Post(new { type = "debug-close-settings" });
            await Task.Delay(400);

            foreach (var (lw, lh) in sizes)
            {
                float s = DpiScale;
                SetSizeExact((int)Math.Round(lw * s), (int)Math.Round(lh * s));
                await Task.Delay(430);

                string tag = $"{lw}x{lh}";
                string probe = await _web!.CoreWebView2.ExecuteScriptAsync(probeJs);
                File.WriteAllText(Path.Combine(dir, $"probe_{tag}.json"), Unquote(probe),
                    new UTF8Encoding(false));

                await using (var fs = File.Create(Path.Combine(dir, $"main_{tag}.png")))
                {
                    await _web.CoreWebView2.CapturePreviewAsync(
                        CoreWebView2CapturePreviewImageFormat.Png, fs);
                }
            }

            // 最小尺寸下打开设置面板，确认内容可滚动而非被裁掉
            SetSizeExact((int)Math.Round(390 * DpiScale), (int)Math.Round(320 * DpiScale));
            Post(new { type = "open-settings" });
            await Task.Delay(600);

            string sheetProbe = await _web!.CoreWebView2.ExecuteScriptAsync(
                "JSON.stringify({sh:document.querySelector('.sheet-body').scrollHeight," +
                "ch:document.querySelector('.sheet-body').clientHeight," +
                "saveBtn:(()=>{const r=document.getElementById('btnSave').getBoundingClientRect();" +
                "return {h:Math.round(r.height),bottom:Math.round(r.bottom),vw:innerWidth,vh:innerHeight}})()})");
            File.WriteAllText(Path.Combine(dir, "probe_sheet_min.json"), Unquote(sheetProbe),
                new UTF8Encoding(false));

            await using (var fs = File.Create(Path.Combine(dir, "sheet_min.png")))
            {
                await _web.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png, fs);
            }

            File.WriteAllText(Path.Combine(dir, "DONE.txt"), "ok", new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(Path.Combine(dir, "ERROR.txt"), ex.ToString(),
                    new UTF8Encoding(false));
            }
            catch { }
        }

        QuitApp();
    }

    /// <summary>ExecuteScriptAsync 返回的是 JSON 字符串字面量，去掉外层引号与转义。</summary>
    private static string Unquote(string s)
    {
        try
        {
            return JsonSerializer.Deserialize<string>(s) ?? s;
        }
        catch
        {
            return s;
        }
    }

    /// <summary>抓界面预览图与状态探针，然后退出。</summary>
    private async Task CaptureDebugAsync(string path)    {
        try
        {
            await Task.Delay(1800);

            string dir = Path.GetDirectoryName(path) ?? Path.GetTempPath();
            Directory.CreateDirectory(dir);
            string mainPath = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + "_main.png");

            const string uiProbe =
                "JSON.stringify({" +
                "dpr:devicePixelRatio,iw:innerWidth,ih:innerHeight," +
                "docW:document.documentElement.scrollWidth," +
                "docH:document.documentElement.scrollHeight," +
                "sheetScroll:document.querySelector('.sheet-body').scrollHeight," +
                "sheetClient:document.querySelector('.sheet-body').clientHeight," +
                "mainScroll:document.querySelector('main').scrollHeight," +
                "mainClient:document.querySelector('main').clientHeight," +
                "srcOpts:document.querySelectorAll('#selSrc option').length," +
                "tgtOpts:document.querySelectorAll('#selTgt option').length," +
                "srcSel:document.getElementById('selSrc').value," +
                "tgtSel:document.getElementById('selTgt').value," +
                "autoLabel:(document.querySelector('#selSrc option[value=auto]')||{}).textContent||''," +
                "hkText:document.getElementById('hkBox').textContent," +
                "hkClass:document.getElementById('hkBox').className," +
                "hkHint:document.getElementById('hkHint').textContent," +
                "hkHintClass:document.getElementById('hkHint').className," +
                "saveDisabled:document.getElementById('btnSave').disabled," +
                "needKeyVisible:(()=>{const e=document.getElementById('needKey');" +
                "return !!e && e.offsetParent !== null && getComputedStyle(e).display !== 'none';})()," +
                "needKeyText:(document.getElementById('needKey')||{}).innerText||''," +
                // tooltip 是否被裁切：长文案靠这个才能发现问题
                "tipCheck:(()=>{const t=document.getElementById('tip');" +
                "const pin=document.getElementById('btnPin');" +
                "const txt=(pin.dataset&&pin.dataset.tip)||'';" +
                "if(!txt) return {text:'',ok:null};" +
                "t.textContent=txt;t.style.left='-9999px';t.style.top='0';" +
                "t.classList.add('show');" +
                "const r=t.getBoundingClientRect();" +
                "const o={text:txt,w:Math.round(r.width),h:Math.round(r.height)," +
                "scrollW:t.scrollWidth,clientW:t.clientWidth," +
                "clipped:t.scrollWidth>t.clientWidth+1," +
                "fitsWindow:r.width<=innerWidth-4};" +
                "t.classList.remove('show');return o;})()," +
                "blurDesc:(document.getElementById('blurDesc')||{}).textContent||''," +
                "pinTip:(document.getElementById('btnPin')||{}).dataset?" +
                "document.getElementById('btnPin').dataset.tip:''," +
                "srcNames:[...document.querySelectorAll('#selSrc option')].map(o=>o.textContent)," +
                "tgtNames:[...document.querySelectorAll('#selTgt option')].map(o=>o.textContent)," +
                "sheetScrollTop:document.querySelector('.sheet-body').scrollTop," +
                "hkInView:(()=>{const b=document.getElementById('hkBox');" +
                "const r=b.getBoundingClientRect();" +
                "return r.top>=0 && r.bottom<=innerHeight+1;})()" +
                "})";

            string probe = await _web!.CoreWebView2.ExecuteScriptAsync(uiProbe);
            File.WriteAllText(Path.Combine(dir, "probe.json"), Unquote(probe),
                new UTF8Encoding(false));

            // 布局剖析：把关键元素的位置、尺寸、字号、间距全导出来，
            // 用于判断对齐、留白、比例是否有问题（肉眼看图容易漏细节）
            const string layoutJs = """
                (() => {
                  const pick = [
                    '.titlebar', '.logo', '.app-name', '.tb',
                    'main', '.dirbar', 'select.lang', '.swap',
                    '.input-wrap', 'textarea', '.actions',
                    '#btnTranslate', '#btnClear', '.result', '#placeholder',
                    '.result-tools', '.result-text', '.keys', '.keys kbd', '.ph-kbd'
                  ];
                  const out = {};
                  const vw = innerWidth, vh = innerHeight;
                  for (const sel of pick) {
                    const list = [...document.querySelectorAll(sel)];
                    out[sel] = list.map(el => {
                      const r = el.getBoundingClientRect();
                      const cs = getComputedStyle(el);
                      return {
                        x: +r.left.toFixed(1), y: +r.top.toFixed(1),
                        w: +r.width.toFixed(1), h: +r.height.toFixed(1),
                        fs: cs.fontSize, fw: cs.fontWeight,
                        pad: cs.padding, gap: cs.gap,
                        color: cs.color, bg: cs.backgroundColor,
                        radius: cs.borderRadius
                      };
                    });
                  }
                  // 垂直节奏：相邻主块之间的间距
                  const blocks = ['main', '.dirbar', '.input-wrap', '.actions', '.result'];
                  const rhythm = [];
                  let prevBottom = null, prevName = null;
                  for (const sel of blocks) {
                    const el = document.querySelector(sel);
                    if (!el) continue;
                    const r = el.getBoundingClientRect();
                    if (prevBottom !== null) {
                      rhythm.push({ from: prevName, to: sel,
                                    gap: +(r.top - prevBottom).toFixed(1) });
                    }
                    prevBottom = r.bottom; prevName = sel;
                  }
                  // 复制按钮的排布方式。
                  // 注意：不能用"矩形是否重叠"判断遮挡 —— 浮动元素本身就和
                  // 文字盒子重叠，但浏览器会让文字绕开它。真正的判据是 float 生效，
                  // 以及首行文字的实际右边界是否被让位。
                  let tools = null;
                  try {
                  const toolsEl = document.querySelector('.result-tools');
                  const rtextEl = document.querySelector('.result-text');
                  if (toolsEl && rtextEl && rtextEl.offsetParent !== null) {
                    const cs = getComputedStyle(toolsEl);
                    const tr = toolsEl.getBoundingClientRect();

                    // 用 Range 量出首行实际占用的右边界
                    let firstLineRight = null;
                    const node = rtextEl.firstChild;
                    if (node && node.nodeType === 3 && node.length > 1) {
                      const range = document.createRange();
                      range.setStart(node, 0);
                      range.setEnd(node, Math.min(40, node.length));
                      const rects = [...range.getClientRects()];
                      if (rects.length) {
                        firstLineRight = +Math.max(...rects.map(r => r.right)).toFixed(1);
                      }
                    }

                    tools = {
                      position: cs.position,
                      cssFloat: cs.getPropertyValue('float'),
                      toolsLeft: +tr.left.toFixed(1),
                      toolsTop: +tr.top.toFixed(1),
                      firstLineRight,
                      // float 生效 且 首行没有延伸到按钮left之后 = 正确
                      ok: cs.position === 'static' &&
                          cs.getPropertyValue('float') === 'right' &&
                          (firstLineRight === null || firstLineRight <= tr.left + 2)
                    };
                  }
                  } catch (e) {
                    tools = { error: String(e && e.message || e) };
                  }

                  return JSON.stringify({ vw, vh, out, rhythm, tools });
                })()
                """;
            string layout = await _web!.CoreWebView2.ExecuteScriptAsync(layoutJs);
            File.WriteAllText(Path.Combine(dir, "layout.json"), Unquote(layout),
                new UTF8Encoding(false));

            File.WriteAllText(Path.Combine(dir, "cs.json"),
                JsonSerializer.Serialize(new
                {
                    deviceDpi = DeviceDpi,
                    clientW = ClientSize.Width,
                    clientH = ClientSize.Height,
                    windowW = Width,
                    windowH = Height,
                    trayText = _tray?.Text ?? "",
                    hotkey = _cfg.Hotkey,
                    hotkeyOk = _hotkeyOk,
                    hotkeyReplacedFrom = _hotkeyReplacedFrom,
                    // 用于排查"置顶是否真的生效"
                    topMostProp = TopMost,
                    cfgAlwaysOnTop = _cfg.AlwaysOnTop,
                    exStyle = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE),
                    hasTopMostBit = (Native.GetWindowLong(Handle, Native.GWL_EXSTYLE)
                                     & Native.WS_EX_TOPMOST) != 0,
                }), new UTF8Encoding(false));

            await using (var fs = File.Create(path))
            {
                await _web.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png, fs);
            }

            Post(new { type = "debug-close-settings" });
            await Task.Delay(700);

            await using (var fs = File.Create(mainPath))
            {
                await _web.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png, fs);
            }

            // 再抓一张"填了内容"的状态：空界面看不出真实排版，
            // 长文本的行高、结果区密度只能靠有内容时才判断得准
            string dirFilled = Path.Combine(dir, "filled");
            Directory.CreateDirectory(dirFilled);

            await _web!.CoreWebView2.ExecuteScriptAsync("""
                (() => {
                  const i = document.getElementById('input');
                  i.value = '人工智能正在迅速改变我们的工作方式。' +
                            '它可以帮助人们处理大量重复性任务，提升效率；' +
                            '但同时也会带来新的挑战，比如技能更新的压力。';
                  document.getElementById('resultText').textContent =
                    'Artificial intelligence is rapidly changing the way we work. ' +
                    'It can help people handle a large number of repetitive tasks and ' +
                    'improve efficiency; but at the same time it also brings new ' +
                    'challenges, such as the pressure to update skills.';
                  document.getElementById('result').classList.add('has');
                  return 'ok';
                })()
                """);
            await Task.Delay(400);

            string filledPath = Path.Combine(dirFilled, "main.png");
            await using (var fs = File.Create(filledPath))
            {
                await _web.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png, fs);
            }

            // 布局数据也重新采一次（有内容时高度分配可能变化）
            string filledLayout = await _web.CoreWebView2.ExecuteScriptAsync(layoutJs);
            File.WriteAllText(Path.Combine(dirFilled, "layout.json"),
                Unquote(filledLayout), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dirFilled, "layout.raw.txt"),
                filledLayout ?? "(null)", new UTF8Encoding(false));

            // 清空并打开设置，抓设置面板
            await _web.CoreWebView2.ExecuteScriptAsync("""
                document.getElementById('input').value = '';
                document.getElementById('result').classList.remove('has');
                'ok'
                """);
            Post(new { type = "open-settings" });
            await Task.Delay(900);

            // 设置面板的元素几何：判断表单节奏、对齐、留白
            string sheetLayout = await _web.CoreWebView2.ExecuteScriptAsync("""
                (() => {
                  const body = document.querySelector('.sheet-body');
                  const out = [];
                  for (const el of body.children) {
                    const r = el.getBoundingClientRect();
                    const cs = getComputedStyle(el);
                    out.push({
                      tag: el.tagName.toLowerCase(),
                      cls: el.className || '',
                      id: el.id || '',
                      text: (el.innerText || '').replace(/\s+/g, ' ').slice(0, 26),
                      y: +r.top.toFixed(1),
                      h: +r.height.toFixed(1),
                      bottom: +r.bottom.toFixed(1),
                      display: cs.display
                    });
                  }
                  return JSON.stringify({
                    bodyTop: +body.getBoundingClientRect().top.toFixed(1),
                    bodyH: +body.clientHeight.toFixed(1),
                    scrollH: body.scrollHeight,
                    gap: getComputedStyle(body).gap,
                    items: out
                  });
                })()
                """);
            File.WriteAllText(Path.Combine(dirFilled, "sheet-layout.json"),
                Unquote(sheetLayout), new UTF8Encoding(false));


            string sheetPath = Path.Combine(dirFilled, "sheet.png");
            await using (var fs = File.Create(sheetPath))
            {
                await _web.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png, fs);
            }

            // 历史面板：文档里要有一张能看出"记录长什么样"的图
            await _web.CoreWebView2.ExecuteScriptAsync(
                "document.getElementById('btnSheetCancel').click()," +
                "document.getElementById('btnHistory').click()");
            await Task.Delay(900);

            await using (var fs = File.Create(Path.Combine(dirFilled, "history.png")))
            {
                await _web.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png, fs);
            }

            // 设置面板滚到底：存储位置那一段同样需要配图
            await _web.CoreWebView2.ExecuteScriptAsync(
                "document.getElementById('btnHistClose').click()," +
                "document.getElementById('btnSettings').click()");
            await Task.Delay(900);

            await _web.CoreWebView2.ExecuteScriptAsync("""
                (() => {
                  const b = document.querySelector('#sheet .sheet-body');
                  b.scrollTop = b.scrollHeight;
                  return 'ok';
                })()
                """);
            await Task.Delay(400);

            // 截图会进文档、进公开仓库，而这两行显示的是本机真实路径。
            // 直接换成形态相同的演示路径：保留盘符、层级和长度（截断效果
            // 才是要展示的重点），但不暴露任何本机信息。
            string scrubbed = Unquote(await _web.CoreWebView2.ExecuteScriptAsync("""
                (() => {
                  const demo = {
                    dataDirText: 'C:\\Users\\User\\AppData\\Roaming\\LocalTranslator',
                    installDirText: 'C:\\Users\\User\\AppData\\Local\\Programs\\LocalTranslator'
                  };
                  const out = {};
                  for (const id of Object.keys(demo)) {
                    const span = document.getElementById(id);
                    if (!span) continue;
                    span.textContent = demo[id];
                    out[id] = span.textContent;
                  }
                  return JSON.stringify(out);
                })()
                """));
            File.WriteAllText(Path.Combine(dirFilled, "scrubbed-paths.json"),
                scrubbed, new UTF8Encoding(false));
            await Task.Delay(300);

            await using (var fs = File.Create(Path.Combine(dirFilled, "storage.png")))
            {
                await _web.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png, fs);
            }
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
        }

        QuitApp();
    }

    /// <summary>
    /// 自检：设置面板里的「创建桌面快捷方式」能不能真的建出文件。
    ///
    /// 只验证"点了按钮之后桌面上多了这个 lnk"，不验证图标好不好看。
    /// 跑之前记下原来有没有，跑完按原样还原——这个按钮会覆盖同名文件，
    /// 不能让自检把用户自己的图标换成测试产物。
    /// </summary>
    private async Task RunShortcutTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();

        async Task<string> Js(string js) => Unquote(await _web!.CoreWebView2.ExecuteScriptAsync(js));

        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string lnk = Path.Combine(desktop, Installer.AppName + ".lnk");

        bool hadBefore = File.Exists(lnk);
        byte[]? backup = hadBefore ? File.ReadAllBytes(lnk) : null;

        try
        {
            log.AppendLine($"① 桌面原有快捷方式: {hadBefore}");

            // 删掉再点按钮，才能证明是"按钮建的"而不是"本来就在"
            if (hadBefore) File.Delete(lnk);
            log.AppendLine($"② 删除后: {File.Exists(lnk)}");

            // 打开设置面板并滚到底，让按钮真实可见
            await Js("document.getElementById('btnSettings').click()");
            await Task.Delay(700);
            await Js("""
                (() => {
                  const b = document.querySelector('#sheet .sheet-body');
                  b.scrollTop = b.scrollHeight;
                  return 'ok';
                })()
                """);
            await Task.Delay(400);

            log.AppendLine("③ 按钮状态: " + await Js("""
                JSON.stringify({
                  exists: !!document.getElementById('btnCreateLnk'),
                  text: document.getElementById('btnCreateLnk')?.textContent,
                  visible: (() => {
                    const b = document.getElementById('btnCreateLnk');
                    if (!b) return false;
                    const r = b.getBoundingClientRect();
                    return r.width > 0 && r.height > 0;
                  })()
                })
                """));

            await Js("document.getElementById('btnCreateLnk').click()");

            // 等回执：按钮文案会从「创建中…」变成「重新创建」或「重试」
            string text = "";
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(300);
                text = await Js("document.getElementById('btnCreateLnk').textContent");
                if (text != "创建中…") break;
            }

            log.AppendLine($"④ 点击后按钮文案: {text}");
            log.AppendLine($"⑤ 桌面出现快捷方式: {File.Exists(lnk)}");
            log.AppendLine("⑥ 提示条: " + await Js("""
                (() => {
                  const m = document.getElementById('msg');
                  return JSON.stringify({
                    shown: m?.classList.contains('show'),
                    text: m?.querySelector('.msg-text')?.textContent || ''
                  });
                })()
                """));
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR: " + ex);
        }
        finally
        {
            // 还原：原来有就写回原字节，原来没有就删掉测试产物
            try
            {
                if (backup is not null) File.WriteAllBytes(lnk, backup);
                else if (File.Exists(lnk)) File.Delete(lnk);
                log.AppendLine($"还原完成（桌面快捷方式: {File.Exists(lnk)}，原本 {hadBefore}）");
            }
            catch (Exception ex)
            {
                log.AppendLine("还原失败: " + ex.Message);
            }

            File.WriteAllText(Path.Combine(dir, "shortcuttest.txt"),
                log.ToString(), new System.Text.UTF8Encoding(false));

            Close();
        }
    }
}
