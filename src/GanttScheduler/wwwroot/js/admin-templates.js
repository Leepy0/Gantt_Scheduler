// 관리 > 유형·단계: 유형의 과제명 규칙(유형 편집 시트)과 템플릿 묶음(유형 아래 패널).
// 규칙의 해석·미리보기, 묶음 글의 해석은 서버가 한다(Admin?handler=TitlePreview·TemplateSetPreview)
var AdminTemplates = (function () {
    'use strict';

    var esc = App.esc, icon = App.icon;

    // ── 과제명 규칙 ──
    function titleRuleHtml(n, isAdmin) {
        var dis = isAdmin ? '' : ' disabled';
        return '<div class="field" data-field="titleRule"><span class="label">과제명 규칙 <span class="opt">선택</span></span>' +
            '<input name="titleRule" maxlength="200" autocomplete="off" spellcheck="false" value="' + esc(n.titleRule || '') + '"' + dis + ' data-rule-input />' +
            (isAdmin ? '<div class="rule-palette" data-rule-palette aria-label="넣을 항목"></div>' : '') +
            '<span class="hint" data-rule-hint>항목을 누르면 커서 자리에 들어갑니다. 값이 없는 항목은 빠지고 빈칸은 하나로 줄입니다. {차수}는 같은 이름의 과제가 있을 때만 2차·3차가 됩니다. ' +
            '등록 화면은 이 규칙으로 과제명을 채우고, 사람이 바로 고칠 수 있습니다. 바꿔도 이미 등록된 과제의 이름은 그대로입니다.</span>' +
            '<div class="paste-preview" data-rule-preview></div></div>';
    }

    function bindTitleRule(form, n, url) {
        var input = form.querySelector('[data-rule-input]');
        var palette = form.querySelector('[data-rule-palette]');
        var box = form.querySelector('[data-rule-preview]');
        var timer = null, seq = 0;
        // 항목 단추를 누르면 입력칸의 포커스가 빠진다 — 마지막 커서 자리를 기억해 둔다(처음은 끝)
        var caret = null;
        ['keyup', 'click', 'select', 'input'].forEach(function (ev) { input.addEventListener(ev, function () { caret = [input.selectionStart, input.selectionEnd]; }); });
        async function preview() {
            var my = ++seq;
            try {
                var r = await App.post(url('TitlePreview'), { categoryId: n.id, rule: input.value });
                if (my !== seq) return;
                if (palette && !palette.childElementCount) {
                    palette.innerHTML = r.tokens.map(function (t) { return '<button type="button" class="btn small" data-token="' + esc(t) + '">{' + esc(t) + '}</button>'; }).join('');
                }
                input.placeholder = r.defaultRule;
                box.innerHTML = r.rows.length
                    ? '<div class="table-scroll"><table class="simple-table" data-rule-rows><thead><tr><th>지금 이름</th><th>규칙대로 만든 이름</th></tr></thead><tbody>' +
                      r.rows.map(function (x) {
                          var same = x.current === x.composed;
                          return '<tr><td>' + esc(x.current) + '</td><td>' + esc(x.composed) + ' <span class="chip' + (same ? ' ok' : '') + '">' + (same ? '같음' : '다름') + '</span></td></tr>';
                      }).join('') + '</tbody></table></div>'
                    : '<p class="hint">이 유형의 과제가 없어 미리 볼 이름이 없습니다.</p>';
                box.insertAdjacentHTML('afterbegin', '<p class="hint">미리보기: 이 유형의 최근 과제에 적용하면 (구분은 지금 이름에서 찾습니다)</p>');
            } catch (err) {
                if (my !== seq) return;
                box.innerHTML = '<p class="form-error" data-rule-error>' + icon('alert') + '<span>' + esc(err.message) + '</span></p>';
            }
        }
        input.addEventListener('input', function () { clearTimeout(timer); timer = setTimeout(preview, 300); });
        if (palette) palette.addEventListener('click', function (e) {
            var b = e.target.closest('[data-token]');
            if (!b) return;
            var token = '{' + b.dataset.token + '}';
            var at = caret ? caret[0] : input.value.length;
            var end = caret ? caret[1] : at;
            var before = input.value.slice(0, at), after = input.value.slice(end);
            var pad = before && !/\s$/.test(before) ? ' ' : '';
            input.value = before + pad + token + (after && !/^\s/.test(after) ? ' ' : '') + after;
            var pos = (before + pad + token).length;
            input.focus();
            input.setSelectionRange(pos, pos);
            input.dispatchEvent(new Event('input', { bubbles: true }));
        });
        preview();
    }

    // ── 템플릿 묶음 ──
    var sets = {};      // 유형 Id → 목록

    function setsHtml(category, list, isAdmin) {
        var html = '<div class="column-head"><span>템플릿 묶음 · ' + esc(category.name) + '</span><span class="count">' + list.length + '</span></div>' +
            '<p class="hint">기본 단계 말고도 고를 수 있는 단계·작업 구성입니다. 등록 화면의 \'템플릿\'에 기본 단계와 함께 보입니다. 기본 단계와 이름이 같은 단계는 종류(검수·입고)·체크리스트를 이어받습니다.</p>' +
            '<div class="column-list">';
        if (!list.length) html += '<p class="column-empty">등록된 묶음이 없습니다.</p>';
        list.forEach(function (s, i) {
            var extra = ['단계 ' + s.stages, '작업 ' + s.works].join(' · ');
            html += '<div class="node' + (s.active ? '' : ' off') + '" data-set="' + s.id + '">' +
                '<button type="button" class="node-main" data-set-edit="' + s.id + '"><span class="node-name">' + esc(s.name) + '</span>' +
                '<span class="node-extra">' + esc(extra) + '</span>' +
                (s.active ? '' : '<span class="chip">사용 중지</span>') +
                (s.issues.length ? '<span class="chip alarm">' + icon('alert') + '문제 ' + s.issues.length + '</span>' : '') + '</button>';
            if (isAdmin) {
                html += '<span class="node-actions">' +
                    '<button type="button" class="btn icon small" data-set-move="' + s.id + ':-1" aria-label="위로"' + (i === 0 ? ' disabled' : '') + '>' + icon('up') + '</button>' +
                    '<button type="button" class="btn icon small" data-set-move="' + s.id + ':1" aria-label="아래로"' + (i === list.length - 1 ? ' disabled' : '') + '>' + icon('down') + '</button>' +
                    '<button type="button" class="btn icon small" data-set-edit="' + s.id + '" aria-label="편집">' + icon('edit') + '</button></span>';
            }
            html += '</div>';
        });
        html += '</div>';
        if (isAdmin) html += '<div class="tw-foot"><button type="button" class="btn" data-set-add>' + icon('plus') + '묶음 추가</button></div>';
        return html;
    }

    function previewHtml(pv) {
        var html = pv.issues.length
            ? pv.issues.map(function (m) { return '<p class="form-error row-issue">' + icon('alert') + '<span>' + esc(m) + '</span></p>'; }).join('')
            : '<p class="form-note" data-set-ok>' + icon('check') + '<span>단계 ' + pv.stages.length + '개 · 작업 ' + pv.stages.reduce(function (a, s) { return a + s.works.length; }, 0) + '개</span></p>';
        if (pv.stages.length) {
            html += '<div class="table-scroll"><table class="simple-table"><thead><tr><th>단계</th><th class="num">기간</th><th>작업 (시작 +근무일, 기간)</th></tr></thead><tbody>' +
                pv.stages.map(function (s) {
                    return '<tr><td>' + esc(s.name) + (s.parallel ? ' <span class="chip">동시</span>' : '') + '</td><td class="num">' + (s.defaultWorkDays != null ? s.defaultWorkDays + '일' : '미정') + '</td>' +
                        '<td>' + esc(s.works.join(', ') || '-') + '</td></tr>';
                }).join('') + '</tbody></table></div>';
        }
        return html;
    }

    function render(container, category, isAdmin, url) {
        if (!container || !category) return;
        var draw = function () { container.innerHTML = setsHtml(category, sets[category.id] || [], isAdmin); };
        if (sets[category.id]) draw();
        else container.innerHTML = '<div class="loading"><span class="spinner"></span>불러오는 중…</div>';
        App.get(url('TemplateSets') + '&categoryId=' + category.id).then(function (r) {
            sets[category.id] = r.sets;
            if (container.isConnected) draw();
        }, function (err) { container.innerHTML = '<p class="form-error">' + icon('alert') + '<span>' + esc(err.message) + '</span></p>'; });

        container.onclick = async function (e) {
            var t;
            if ((t = e.target.closest('[data-set-move]'))) {
                var m = t.dataset.setMove.split(':');
                try { sets[category.id] = (await App.post(url('TemplateSetMove'), { id: +m[0], categoryId: category.id, dir: +m[1] })).sets; draw(); }
                catch (err) { App.toast(err.message, 'error'); }
            } else if ((t = e.target.closest('[data-set-edit]'))) {
                open(category, (sets[category.id] || []).filter(function (s) { return s.id === +t.dataset.setEdit; })[0], isAdmin, url, draw);
            } else if (e.target.closest('[data-set-add]')) {
                open(category, null, isAdmin, url, draw);
            }
        };
    }

    function open(category, s, isAdmin, url, draw) {
        var dis = isAdmin ? '' : ' disabled';
        var timer = null, seq = 0;
        App.sheet({
            title: (s ? '템플릿 묶음 · ' + s.name : '템플릿 묶음 추가') + ' (' + category.name + ')',
            wide: true,
            primary: isAdmin ? (s ? '저장' : '추가') : null,
            html: '<label class="field" data-field="name"><span class="label">이름</span><input name="name" maxlength="100" required value="' + esc(s ? s.name : '') + '" placeholder="예: AGV 증설"' + dis + ' /></label>' +
                '<label class="field" data-field="body"><span class="label">단계·작업</span><textarea name="body" rows="12" spellcheck="false" class="mono"' + dis + '>' + esc(s ? s.body : '') + '</textarea></label>' +
                (isAdmin ? '<div class="inline-btns"><button type="button" class="btn small" data-set-starter>' + icon('copy') + '기본 단계로 채우기</button></div>' : '') +
                '<span class="hint">칸: 단계, 작업명, 시작(근무일), 기간(근무일), 선행 작업, 동시 — 쉼표나 TAB, 한 줄에 하나. 작업명이 비면 단계 줄(기간 = 앞 단계 목표일부터 이 단계 목표일까지의 근무일, 비우면 미정), ' +
                '있으면 그 단계의 작업(시작 = 단계 시작일부터 센 근무일). 선행 작업은 같은 단계의 작업명입니다.</span>' +
                (s && isAdmin ? '<label class="check"><input type="checkbox" name="active"' + (s.active ? ' checked' : '') + ' />등록 화면에 보이기</label>' : '') +
                '<div class="paste-preview" data-set-preview></div>',
            danger: !isAdmin || !s ? null : {
                label: '삭제',
                onClick: async function (sheet) {
                    var ok = await App.confirm({ title: '삭제', message: '"' + s.name + '" 묶음을 삭제합니다. 이미 등록한 과제는 그대로입니다.', verb: '삭제' });
                    if (!ok) return;
                    try {
                        sets[category.id] = (await App.post(url('TemplateSetToggle'), { id: s.id, categoryId: category.id, active: null, dir: 0 })).sets;
                        draw();
                        sheet.close();
                        App.toast('삭제했습니다.');
                    } catch (err) { sheet.setError(err.message, err.field); }
                }
            },
            onOpen: function (form, sheet) {
                var box = form.querySelector('[data-set-preview]');
                async function check() {
                    var my = ++seq;
                    if (!form.elements.body.value.trim()) { box.innerHTML = ''; return; }
                    try {
                        var r = await App.post(url('TemplateSetPreview'), { body: form.elements.body.value });
                        if (my === seq) box.innerHTML = previewHtml(r.preview);
                    } catch (err) { if (my === seq) sheet.setError(err.message, err.field); }
                }
                form.elements.body.addEventListener('input', function () { clearTimeout(timer); timer = setTimeout(check, 400); });
                var starter = form.querySelector('[data-set-starter]');
                if (starter) starter.addEventListener('click', function () {
                    App.busy(starter, async function () {
                        if (form.elements.body.value.trim() && !(await App.confirm({ title: '바꾸기', message: '지금 적은 내용을 기본 단계로 바꿉니다.', verb: '바꾸기' }))) return;
                        try {
                            form.elements.body.value = (await App.get(url('TemplateSetStarter') + '&categoryId=' + category.id)).text;
                            check();
                        } catch (err) { sheet.setError(err.message, err.field); }
                    });
                });
                check();
            },
            onClose: function () { clearTimeout(timer); },
            onSubmit: async function (form) {
                var f = form.elements;
                var r = await App.post(url('TemplateSetSave'), { id: s ? s.id : null, categoryId: category.id, name: f.name.value, body: f.body.value });
                if (s && f.active && f.active.checked !== s.active)
                    r = await App.post(url('TemplateSetToggle'), { id: s.id, categoryId: category.id, active: f.active.checked, dir: 0 });
                sets[category.id] = r.sets;
                draw();
                App.toast(s ? '저장했습니다.' : '묶음을 추가했습니다.');
            }
        });
    }

    return { titleRuleHtml: titleRuleHtml, bindTitleRule: bindTitleRule, render: render };
})();
