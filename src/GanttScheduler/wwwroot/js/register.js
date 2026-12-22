// 과제 등록: (1) 과제명 — 기본 정보를 고르면 서버가 유형의 규칙으로 만든 이름을 입력칸에 바로 채운다. 사람이 고치면 그 뒤로는 덮어쓰지 않는다.
// (2) 단계·작업 표 — 템플릿·비슷한 과제·붙여넣기로 채우고 한 표에서 고친다. 표는 붙여넣기 글(TAB)로 바꿔 서버 미리보기(Edit?handler=PastePreview)로
// 검증·계산(근무일·작업 기준 목표일·간격)을 받고, 등록할 때 같은 글을 Form.PasteText 로 보낸다. 날짜·근무일 계산은 하지 않는다(서버가 준다)
(function () {
    'use strict';

    var form = document.getElementById('edit-form');
    var bodyEl = document.getElementById('tree-body');
    if (!form || !bodyEl) return;

    var esc = App.esc, icon = App.icon;
    var meta = App.data();
    var startInput = document.getElementById('Form_StartDate');
    var locationInput = document.getElementById('location-id');

    function url(handler, query) { return App.url('/Projects/Edit?handler=' + handler + (query ? '&' + query : '')); }
    function categoryId() {
        var c = form.querySelector('input[name="Form.CategoryId"]:checked');
        return c ? +c.value : 0;
    }
    function startValue() { return startInput.value || ''; }
    function q(params) {
        return Object.keys(params).filter(function (k) { return params[k] != null && params[k] !== ''; })
            .map(function (k) { return k + '=' + encodeURIComponent(params[k]); }).join('&');
    }

    // ════════════════ 과제명 ════════════════
    var titleInput = document.getElementById('Form_Title');
    var titleAuto = document.getElementById('title-auto');
    var titleHint = document.getElementById('title-hint');
    var purposeInput = document.getElementById('purpose');
    var vendorInput = document.getElementById('Form_Vendor');
    var auto = !titleAuto || titleAuto.value !== 'False';
    var titleTimer = null, titleSeq = 0, lastSuggestion = null;

    function setAuto(on) {
        auto = on;
        if (titleAuto) titleAuto.value = on ? 'True' : 'False';
        renderTitleHint();
    }

    function renderTitleHint() {
        var s = lastSuggestion;
        var html = '';
        if (auto) {
            html = '<span class="title-mode"' + (s ? ' title="규칙 ' + esc(s.rule) + '"' : '') + '>' + icon('bolt') + '기본 정보로 자동 완성</span>';
        } else {
            html = '<span class="title-mode manual">' + icon('edit') + '직접 고친 이름</span>' +
                (s && s.title && s.title !== titleInput.value ? '<button type="button" class="btn small ghost" data-title-reset>규칙대로: ' + esc(s.title) + '</button>' : '');
        }
        if (s && s.duplicate && auto) html += '<span class="chip warn" data-title-dup>' + icon('alert') + '같은 이름의 과제가 있음</span>';
        titleHint.innerHTML = html;
    }

    function items() {
        var list = [];
        document.querySelectorAll('#items .item-row').forEach(function (row) {
            var type = +row.querySelector('[data-k=TypeId]').value;
            if (type) list.push({ typeId: type, quantity: +(row.querySelector('[data-k=Quantity]').value || 0), note: null });
        });
        return list;
    }

    async function suggest() {
        var cat = categoryId();
        if (!cat) return;
        var my = ++titleSeq;
        try {
            var r = await App.post(url('Title'), {
                categoryId: cat, locationId: +(locationInput.value || 0), items: items(),
                purpose: purposeInput ? purposeInput.value : null, vendor: vendorInput ? vendorInput.value : null, startDate: startValue() || null
            });
            if (my !== titleSeq) return;
            lastSuggestion = r.suggestion;
            if (auto) titleInput.value = r.suggestion.title;
            renderTitleHint();
        } catch (err) { /* 이름 채우기는 도움일 뿐 — 실패해도 입력은 막지 않는다 */ }
    }
    function suggestSoon() { clearTimeout(titleTimer); titleTimer = setTimeout(suggest, 250); }

    if (titleInput && titleHint) {
        titleInput.addEventListener('input', function () {
            // 다 지우면 다시 규칙으로 채운다
            if (!titleInput.value.trim()) { setAuto(true); suggestSoon(); return; }
            if (auto) setAuto(false);
        });
        titleHint.addEventListener('click', function (e) {
            if (!e.target.closest('[data-title-reset]')) return;
            setAuto(true);
            if (lastSuggestion) titleInput.value = lastSuggestion.title;
            suggest();
        });
        form.addEventListener('change', function (e) {
            if (e.target.closest('#cascade, #items') || e.target.name === 'Form.CategoryId') suggestSoon();
        });
        document.getElementById('items').addEventListener('input', suggestSoon);
        [purposeInput, vendorInput, startInput].forEach(function (el) { if (el) el.addEventListener('input', suggestSoon); });
        renderTitleHint();
    }

    // 구분 칩: 누르면 입력칸에 넣는다(같은 칩을 다시 누르면 비운다). 직접 적으면 맞는 칩을 켠다
    var chips = document.getElementById('purpose-chips');
    function syncChips() {
        if (!chips || !purposeInput) return;
        chips.querySelectorAll('[data-purpose]').forEach(function (b) {
            b.setAttribute('aria-pressed', String(b.dataset.purpose === purposeInput.value.trim()));
        });
    }
    if (chips && purposeInput) {
        chips.addEventListener('click', function (e) {
            var b = e.target.closest('[data-purpose]');
            if (!b) return;
            purposeInput.value = purposeInput.value.trim() === b.dataset.purpose ? '' : b.dataset.purpose;
            syncChips();
            suggestSoon();
        });
        purposeInput.addEventListener('input', syncChips);
        syncChips();
    }

    // ════════════════ 단계·작업 표 ════════════════
    var pasteText = document.getElementById('paste-text');
    var statusEl = document.getElementById('tree-status');
    var templateSel = document.getElementById('tree-template');
    var userNames = Array.prototype.map.call((document.getElementById('user-names') || { options: [] }).options, function (o) { return o.value; });

    var COLS = ['단계', '작업명', '담당', '목표 시작', '목표 종료', '선행 단계', '선행 작업명', '동시'];
    var rows = [];          // { k: 's'|'w', id, name, owner, start, end, par, pred(id) }
    var nextId = 1;
    var pristine = true;    // 사람이 표를 고치지 않았다 — 유형·착수일이 바뀌면 템플릿으로 다시 채운다
    var source = '';        // 상태 줄에 보일 출발점
    var calc = {};          // id → 서버 미리보기 { days, target, auto, gap, issues[] }
    var summary = null;     // 서버 미리보기 요약
    var previewTimer = null, previewSeq = 0, previewedText = null;

    function stageOf(index) {
        for (var i = index; i >= 0; i--) if (rows[i].k === 's') return rows[i];
        return null;
    }
    function byId(id) { return rows.filter(function (r) { return r.id === id; })[0]; }
    function indexOf(id) { for (var i = 0; i < rows.length; i++) if (rows[i].id === id) return i; return -1; }

    // 표 → 붙여넣기 글. 줄 번호: 머리글 1, rows[i] 는 i + 2 (서버 미리보기의 문제를 줄로 찾는다)
    function toText() {
        if (!rows.length) return '';
        var lines = [COLS.join('\t')];
        rows.forEach(function (r, i) {
            var cell = function (v) { return String(v || '').replace(/[\t\r\n]/g, ' ').trim(); };
            if (r.k === 's') {
                lines.push([cell(r.name), '', '', '', cell(r.end), '', '', r.par && i > 0 ? '동시' : ''].join('\t'));
            } else {
                var stage = stageOf(i);
                var pred = r.pred ? byId(r.pred) : null;
                var predStage = pred ? stageOf(indexOf(pred.id)) : null;
                lines.push([cell(stage ? stage.name : ''), cell(r.name) || '(이름 없음)', cell(r.owner), cell(r.start), cell(r.end),
                    pred && predStage !== stage ? cell(predStage && predStage.name) : '', pred ? cell(pred.name) : '', ''].join('\t'));
            }
        });
        return lines.join('\n') + '\n';
    }

    // 서버 미리보기(줄별 해석) → 표. 작업 기준 단계의 목표일은 비워 둔다(등록할 때 다시 맞춘다)
    function fromPreview(pv) {
        var list = [];
        var same = function (a, b) { return String(a || '').trim().toLowerCase() === String(b || '').trim().toLowerCase(); };
        pv.stages.forEach(function (s) {
            list.push({ k: 's', id: nextId++, name: s.name || '', end: s.autoTarget ? '' : (s.targetDate || ''), par: s.parallel });
            pv.works.filter(function (w) { return same(w.stage, s.name); }).forEach(function (w) {
                list.push({ k: 'w', id: nextId++, name: w.title || '', owner: w.owner || '', start: w.planStart || '', end: w.planEnd || '',
                    predName: w.predecessor || '', predStage: w.predecessorStage || s.name });
            });
        });
        // 선행: (단계, 작업명)으로 찾는다
        list.forEach(function (r) {
            if (r.k !== 'w' || !r.predName) return;
            var stage = null;
            for (var i = 0; i < list.length; i++) {
                if (list[i].k === 's') stage = list[i];
                else if (list[i] !== r && same(list[i].name, r.predName) && stage && same(stage.name, r.predStage)) { r.pred = list[i].id; break; }
            }
            delete r.predName; delete r.predStage;
        });
        return list;
    }

    function setRows(list, label) {
        rows = list;
        source = label || '';
        calc = {};
        render();
        preview(true);
    }

    function changed() {
        pristine = false;
        previewSoon();
    }

    // ── 그리기 ──
    function predOptions(r) {
        var html = '<option value="">없음</option>';
        var stage = null;
        rows.forEach(function (x) {
            if (x.k === 's') { stage = x; return; }
            if (x.id === r.id) return;
            html += '<option value="' + x.id + '"' + (r.pred === x.id ? ' selected' : '') + '>' + esc((stage ? stage.name + ' › ' : '') + (x.name || '(이름 없음)')) + '</option>';
        });
        return html;
    }

    function issuesHtml(r) {
        var c = calc[r.id];
        if (!c || !c.issues || !c.issues.length) return '';
        return '<tr class="row-bad-detail" data-issue-for="' + r.id + '"><td colspan="7">' + c.issues.map(function (i) {
            return '<p class="form-error row-issue">' + icon('alert') + '<span>' + (i.column ? '<b>' + esc(i.column) + '</b> ' : '') + esc(i.message) + '</span></p>';
        }).join('') + '</td></tr>';
    }

    function actionsHtml(r, i) {
        return '<td class="tree-act">' +
            '<button type="button" class="btn icon small ghost" data-act="remove" aria-label="삭제" title="삭제">' + icon('x') + '</button></td>';
    }

    function render() {
        if (!rows.length) {
            bodyEl.innerHTML = '<tr class="tree-empty"><td colspan="7">' + (categoryId()
                ? '단계 없음. 템플릿으로 채우거나 \'단계 추가\' 누르기'
                : '유형을 고르면 기본 단계로 채움') + '</td></tr>';
            renderStatus();
            return;
        }
        var html = '';
        rows.forEach(function (r, i) {
            var c = calc[r.id] || {};
            var bad = c.issues && c.issues.length ? ' row-bad' : '';
            if (r.k === 's') {
                var placeholder = c.auto ? '작업 기준' : '미정';
                html += '<tr class="tree-stage' + bad + '" data-id="' + r.id + '">' +
                    '<td class="tree-name"><div class="tree-name-in">' + App.dragGrip() + '<input data-f="name" value="' + esc(r.name) + '" placeholder="단계명" aria-label="단계명" maxlength="50" />' + pastHtml(r) + '</div></td>' +
                    '<td>' + App.treeAddWork() + '</td><td></td>' +
                    '<td><input type="date" data-f="end" value="' + esc(r.end) + '" aria-label="단계 목표일" title="비우면 ' + placeholder + '" />' +
                    (!r.end && c.target ? '<span class="tree-calc tree-auto" data-auto-target>작업 기준 ' + esc(c.target.slice(5)) + '</span>' : (!r.end ? '<span class="tree-calc tree-auto">' + placeholder + '</span>' : '')) + '</td>' +
                    '<td class="num tree-calc">' + (c.gap != null ? (c.gap < 0 ? '<span class="warn">' + c.gap + '</span>' : '+' + c.gap) : '') + '</td>' +
                    '<td>' + (i > 0 ? '<label class="check tree-par"><input type="checkbox" data-f="par"' + (r.par ? ' checked' : '') + ' />앞 단계와 동시</label>' : '') + '</td>' +
                    actionsHtml(r, i) + '</tr>';
            } else {
                html += '<tr class="tree-work' + bad + '" data-id="' + r.id + '">' +
                    '<td class="tree-name"><div class="tree-name-in">' + App.dragGrip() + '<input data-f="name" value="' + esc(r.name) + '" placeholder="작업명" aria-label="작업명" maxlength="200" /></div></td>' +
                    '<td><input data-f="owner" value="' + esc(r.owner) + '" list="user-names" placeholder="과제 담당" aria-label="담당" maxlength="50" /></td>' +
                    '<td><input type="date" data-f="start" data-range-start="plan" value="' + esc(r.start) + '" aria-label="목표 시작" /></td>' +
                    '<td><input type="date" data-f="end" data-range-end="plan" value="' + esc(r.end) + '" aria-label="목표 종료" /></td>' +
                    '<td class="num"><input type="number" data-f="days" min="1" max="999" inputmode="numeric" value="' + (c.days != null ? c.days : '') + '" aria-label="근무일" /></td>' +
                    '<td><select data-f="pred" aria-label="선행 작업">' + predOptions(r) + '</select></td>' +
                    actionsHtml(r, i) + '</tr>';
            }
            html += issuesHtml(r);
        });
        bodyEl.innerHTML = html;
        renderStatus();
        renderGantt();
    }

    // 등록하면 목표일로 완료될 지난 단계(서버 미리보기의 past — '지난 단계 완료 처리'가 켜져 있을 때)
    var completePast = document.getElementById('complete-past');
    function pastOn(r) { return !!(completePast && completePast.checked && calc[r.id] && calc[r.id].past); }
    function pastHtml(r) { return pastOn(r) ? '<span class="chip ok tree-past" data-past>' + icon('check') + '완료 처리</span>' : ''; }

    // ── 간트 미리보기 ──
    // 막대는 표의 값과 서버 미리보기 값(단계 시작 기준일·작업 기준 목표일)으로만 그린다. 끌면 표의 날짜를 바꾸고 다시 미리보기를 받는다
    var ganttBox = document.getElementById('tree-gantt-box');
    var ganttHost = document.getElementById('tree-gantt');
    function stageWorks(index) {
        var list = [];
        for (var i = index + 1; i < rows.length && rows[i].k === 'w'; i++) list.push(rows[i]);
        return list;
    }
    // 앞 단계가 늦어져 다음 단계 일정과 겹치면 뒤 단계 전부(작업 포함)를 같은 일수만큼 민다(사용자 요청 0.10.3).
    // 단계의 끝 = 단계 목표일과 작업 종료 중 가장 늦은 날. 날짜 판정·근무일 기간은 미리보기에서 서버가 다시 본다
    function dayNum(d) { return Math.round(Date.UTC(+d.slice(0, 4), +d.slice(5, 7) - 1, +d.slice(8, 10)) / 86400000); }
    function addDays(d, n) { var x = new Date((dayNum(d) + n) * 86400000); return x.toISOString().slice(0, 10); }
    function stageIndexOf(r) { var i = indexOf(r.id); while (i > 0 && rows[i].k !== 's') i--; return i; }
    function stageEnd(si) {
        var end = rows[si].end || '';
        stageWorks(si).forEach(function (w) { if (w.end && w.end > end) end = w.end; });
        return end || null;
    }
    // si 가 속한 동시 진행 묶음의 마지막 줄(작업 포함) 다음 위치
    function afterGroup(si) {
        var i = si + 1;
        for (;;) {
            while (i < rows.length && rows[i].k === 'w') i++;
            if (i < rows.length && rows[i].par) { i++; continue; }
            return i;
        }
    }
    function pushLater(si, oldEnd) {
        var newEnd = stageEnd(si);
        if (!oldEnd || !newEnd || newEnd <= oldEnd) return;
        var from = afterGroup(si);
        if (from >= rows.length) return;
        // 다음 묶음의 시작 = 그 묶음 작업의 가장 이른 시작(작업이 없으면 단계 목표일)
        var nextStart = null;
        for (var i = from, first = true; i < rows.length; i++) {
            var x = rows[i];
            if (x.k === 's' && !first && !x.par) break;
            first = false;
            var d = x.k === 'w' ? x.start : (stageWorks(i).length ? null : x.end);
            if (d && (!nextStart || d < nextStart)) nextStart = d;
        }
        if (!nextStart || newEnd < nextStart) return;
        var delta = dayNum(newEnd) - dayNum(oldEnd);
        // 1년 넘게 늦춘 값은 연도를 잘못 친 경우가 많다 — 뒤 단계는 그대로 두고 미리보기의 범위 검사에 맡긴다
        if (delta > 366) return;
        var moved = 0;
        for (var j = from; j < rows.length; j++) {
            var y = rows[j];
            if (y.k === 's') { moved++; if (y.end) y.end = addDays(y.end, delta); }
            else { if (y.start) y.start = addDays(y.start, delta); if (y.end) y.end = addDays(y.end, delta); }
        }
        App.toast('뒤 단계 ' + moved + '개 일정 +' + delta + '일 이동');
    }

    function renderGantt() {
        if (!ganttHost || !window.Gantt) return;
        var grows = [];
        rows.forEach(function (r, i) {
            var c = calc[r.id] || {};
            if (r.k === 's') {
                var target = r.end || c.target;
                var works = stageWorks(i);
                var from = c.from;
                works.forEach(function (w) { if (w.start && (!from || w.start < from)) from = w.start; });
                var bars = [];
                if (target && from) {
                    var past = pastOn(r);
                    bars.push({ from: from > target ? target : from, to: target, top: 14, h: 16, cls: past ? 'done' : 'plan' + (grows.length % 2 ? ' alt' : ''),
                        kind: 'plan', title: (r.name || '단계') + ' 목표 ' + target + (past ? ' · 등록 시 완료' : ''),
                        // 작업 기준(목표일을 비운 단계)은 작업 일정이 정하므로 끌지 않는다
                        drag: r.end || !works.length ? 'end' : null });
                }
                grows.push({ key: 'r' + r.id, cls: 'stage', title: r.name || '(단계명 없음)', sub: target ? '목표 ' + target.slice(5) + (r.end ? '' : c.auto ? ' (작업 기준)' : '') : '목표일 미정',
                    height: 44, bars: bars, data: { id: r.id } });
            } else {
                var wb = [];
                if (r.start && r.end && r.start <= r.end) wb.push({ from: r.start, to: r.end, top: 12, h: 14, cls: 'plan', drag: 'move', kind: 'workPlan',
                    title: (r.name || '작업') + ' ' + r.start + ' ~ ' + r.end + (c.days != null ? ' (근무일 ' + c.days + '일)' : '') });
                grows.push({ key: 'r' + r.id, cls: 'work', title: r.name || '(작업명 없음)', sub: r.owner || '', height: 38, bars: wb, data: { id: r.id } });
            }
        });
        var any = grows.some(function (g) { return g.bars.length; });
        ganttBox.hidden = !any;
        if (!any) return;
        Gantt.besideTable(bodyEl, ganttBox, ganttHost, 'id', {
            rows: grows, today: App.today, zoom: 'week', corner: '단계 · 작업', keepScroll: true,
            onRowClick: function (g) { focusRow(g.data.id); },
            onBarDrag: function (g, bar, range) {
                var r = byId(g.data.id);
                if (!r) return;
                var si = stageIndexOf(r), before = stageEnd(si);
                if (r.k === 'w') { r.start = range.from; r.end = range.to; }
                else r.end = range.to;
                pushLater(si, before);
                render();
                changed();
                renderGantt();
            }
        });
    }
    if (completePast) completePast.addEventListener('change', function () { updateCalc(); renderGantt(); });

    function renderStatus() {
        var stages = rows.filter(function (r) { return r.k === 's'; }).length;
        var works = rows.length - stages;
        var html = '';
        if (rows.length) html += '<span>' + (source ? esc(source) + ' · ' : '') + '단계 <b>' + stages + '</b> · 작업 <b>' + works + '</b></span>';
        if (summary && summary.errorCount) html += '<span class="chip alarm" data-tree-errors>' + icon('alert') + '문제 ' + summary.errorCount + '줄</span>';
        else if (summary && rows.length) html += '<span class="chip ok" data-tree-ok>' + icon('check') + '확인됨</span>';
        if (summary && summary.newOwners && summary.newOwners.length)
            html += '<span class="hint" data-tree-new-owners>목록에 없는 담당 ' + esc(summary.newOwners.join(', ')) + ' 은(는) 새 사용자로 등록됨</span>';
        statusEl.innerHTML = html;
        // 지난 단계가 있을 때만 완료 처리 여부를 묻는다
        if (completePast) completePast.closest('label').hidden = !rows.some(function (r) { return calc[r.id] && calc[r.id].past; });
    }

    // 고친 값만 바꿔 그린다 — 다시 그리면 입력 중인 칸의 커서가 사라진다
    function updateCalc() {
        rows.forEach(function (r) {
            var tr = bodyEl.querySelector('tr[data-id="' + r.id + '"]');
            if (!tr) return;
            var c = calc[r.id] || {};
            tr.classList.toggle('row-bad', !!(c.issues && c.issues.length));
            var old = bodyEl.querySelector('tr[data-issue-for="' + r.id + '"]');
            if (old) old.remove();
            var issue = issuesHtml(r);
            if (issue) tr.insertAdjacentHTML('afterend', issue);
            if (r.k === 'w') {
                var days = tr.querySelector('[data-f=days]');
                if (document.activeElement !== days) days.value = c.days != null ? c.days : '';
            } else {
                var cells = tr.children;
                var endCell = cells[3];
                var hint = endCell.querySelector('.tree-calc');
                if (hint) hint.remove();
                if (!r.end) endCell.insertAdjacentHTML('beforeend', c.target ? '<span class="tree-calc tree-auto" data-auto-target>작업 기준 ' + esc(c.target.slice(5)) + '</span>' : '<span class="tree-calc tree-auto">' + (c.auto ? '작업 기준' : '미정') + '</span>');
                cells[4].innerHTML = c.gap != null ? (c.gap < 0 ? '<span class="warn">' + c.gap + '</span>' : '+' + c.gap) : '';
                var oldPast = cells[0].querySelector('[data-past]');
                if (oldPast) oldPast.remove();
                cells[0].querySelector('.tree-name-in').insertAdjacentHTML('beforeend', pastHtml(r));
            }
        });
        renderStatus();
    }

    // ── 서버 미리보기 ──
    function previewSoon() { clearTimeout(previewTimer); previewTimer = setTimeout(function () { preview(false); }, 500); }

    async function preview(redraw) {
        clearTimeout(previewTimer);
        var text = toText();
        pasteText.value = text;
        if (!text || !categoryId()) { summary = null; calc = {}; if (redraw) render(); else renderStatus(); return; }
        var my = ++previewSeq;
        try {
            var r = await App.post(url('PastePreview'), { categoryId: categoryId(), startDate: startValue() || null, text: text });
            if (my !== previewSeq) return;
            previewedText = text;
            summary = r.preview;
            calc = {};
            var byLine = {};
            rows.forEach(function (row, i) { byLine[i + 2] = row; calc[row.id] = { issues: [] }; });
            r.preview.stages.forEach(function (s) {
                var row = byLine[s.line];
                if (!row) return;
                if (row.k === 's') {
                    calc[row.id].target = s.targetDate; calc[row.id].auto = s.autoTarget; calc[row.id].gap = s.gapWorkDays;
                    calc[row.id].from = s.planFrom; calc[row.id].past = s.past;
                }
                calc[row.id].issues = calc[row.id].issues.concat(s.issues);
            });
            r.preview.works.forEach(function (w) {
                var row = byLine[w.line];
                if (!row) return;
                calc[row.id].days = w.workDays;
                calc[row.id].issues = calc[row.id].issues.concat(w.issues);
            });
            if (redraw) render(); else updateCalc();
            renderGantt();
        } catch (err) {
            if (my !== previewSeq) return;
            summary = { errorCount: 1, newOwners: [] };
            statusEl.innerHTML = '<p class="form-error" data-tree-error>' + icon('alert') + '<span>' + esc(err.message) + '</span></p>';
        }
    }

    // ── 편집 ──
    function insertAt(index, row) { rows.splice(index, 0, row); }
    function newWork() { return { k: 'w', id: nextId++, name: '', owner: '', start: '', end: '' }; }
    function newStage() { return { k: 's', id: nextId++, name: '', end: '', par: false }; }

    function focusRow(id, field) {
        var el = bodyEl.querySelector('tr[data-id="' + id + '"] [data-f="' + (field || 'name') + '"]');
        if (el) el.focus();
    }

    // 단계 하나(단계 줄 + 그 작업 줄)의 범위
    function blockOf(index) {
        var end = index + 1;
        while (end < rows.length && rows[end].k === 'w') end++;
        return [index, end];
    }

    function move(id, dir) {
        var i = indexOf(id);
        var r = rows[i];
        if (r.k === 'w') {
            // 작업은 한 줄씩 — 단계 줄을 넘으면 이웃 단계로 들어간다. 첫 줄(단계) 위로는 못 간다
            var j = i + dir;
            if (j < 1 || j >= rows.length) return;
            rows[i] = rows[j];
            rows[j] = r;
        } else {
            var b = blockOf(i);
            var block = rows.slice(b[0], b[1]);
            if (dir < 0) {
                var p = i - 1;
                while (p > 0 && rows[p].k === 'w') p--;
                if (p < 0 || i === 0) return;
                rows.splice(b[0], block.length);
                Array.prototype.splice.apply(rows, [p, 0].concat(block));
            } else {
                if (b[1] >= rows.length) return;
                var nb = blockOf(b[1]);
                var next = rows.slice(nb[0], nb[1]);
                rows.splice(b[0], block.length + next.length);
                Array.prototype.splice.apply(rows, [b[0], 0].concat(next, block));
            }
        }
        render();
        changed();
        focusRow(id);
    }

    function toggleKind(id, k) {
        var i = indexOf(id);
        var r = rows[i];
        if (r.k === k) return;
        if (k === 'w' && i === 0) { App.toast('첫 줄은 단계여야 함', 'error'); return; }
        if (k === 'w') { r.k = 'w'; r.owner = ''; r.start = ''; r.end = ''; delete r.par; }
        else { r.k = 's'; r.end = ''; r.par = false; delete r.pred; }
        rows.forEach(function (x) { if (x.pred === id && r.k === 's') delete x.pred; });
        render();
        changed();
        focusRow(id);
    }

    function remove(id) {
        var i = indexOf(id);
        var r = rows[i];
        var count = r.k === 's' ? blockOf(i)[1] - i : 1;
        // 단계를 지우면 그 작업도 지운다 — 앞 단계로 옮겨 가면 헷갈린다
        var gone = rows.splice(i, count).map(function (x) { return x.id; });
        rows.forEach(function (x) { if (gone.indexOf(x.pred) >= 0) delete x.pred; });
        if (rows.length && rows[0].k !== 's') rows.unshift(newStage());
        render();
        changed();
    }

    bodyEl.addEventListener('input', function (e) {
        var tr = e.target.closest('tr[data-id]');
        if (!tr) return;
        var r = byId(+tr.dataset.id);
        var f = e.target.dataset.f;
        if (f === 'name' || f === 'owner') r[f] = e.target.value;
        else return;
        changed();
    });

    bodyEl.addEventListener('change', async function (e) {
        var tr = e.target.closest('tr[data-id]');
        if (!tr) return;
        var r = byId(+tr.dataset.id);
        var f = e.target.dataset.f;
        var c = calc[r.id] || {};
        var si = stageIndexOf(r), before = stageEnd(si);
        if (f === 'par') r.par = e.target.checked;
        else if (f === 'pred') r.pred = e.target.value ? +e.target.value : null;
        else if (f === 'end') r.end = e.target.value;
        else if (f === 'start') {
            r.start = e.target.value;
            // 시작을 옮기면 근무일 기간을 지켜 종료를 서버가 다시 정한다 (기간 달력으로 시작·종료를 함께 고른 때는 고른 종료 그대로)
            if (r.start && c.days && !e.dpRange) {
                try { r.end = (await App.get(url('WorkEnd', q({ start: r.start, days: c.days })))).end; tr.querySelector('[data-f=end]').value = r.end; }
                catch (err) { /* 종료는 그대로 — 미리보기가 문제를 알린다 */ }
            }
        } else if (f === 'days') {
            var days = +e.target.value;
            if (!r.start || !(days >= 1)) return;
            try { r.end = (await App.get(url('WorkEnd', q({ start: r.start, days: days })))).end; tr.querySelector('[data-f=end]').value = r.end; }
            catch (err) { App.toast(err.message, 'error'); return; }
        } else return;
        if (f === 'end' || f === 'start' || f === 'days') {
            var shifted = before !== stageEnd(si);
            pushLater(si, before);
            if (shifted) render();
        }
        changed();
    });

    // 손잡이 끌기로 순서 변경(단계는 딸린 작업과 함께)
    App.treeDragSort(bodyEl, {
        attr: 'id', rows: function () { return rows; }, keyOf: function (r) { return r.id; },
        moved: function () { render(); changed(); }
    });

    bodyEl.addEventListener('click', function (e) {
        var b = e.target.closest('[data-act]');
        if (!b) return;
        var id = +b.closest('tr[data-id]').dataset.id;
        var act = b.dataset.act;
        if (act === 'remove') remove(id);
        else if (act === 'add-work') {
            var end = blockOf(indexOf(id))[1];
            var w = newWork();
            insertAt(end, w);
            render();
            changed();
            focusRow(w.id);
        }
    });

    bodyEl.addEventListener('keydown', function (e) {
        var tr = e.target.closest('tr[data-id]');
        if (!tr) return;
        var id = +tr.dataset.id;
        var i = indexOf(id);
        if (e.key === 'Enter' && e.target.tagName === 'INPUT') {
            e.preventDefault();
            // 단계 줄에서 Enter: 그 단계의 첫 작업, 작업 줄에서: 바로 아래 작업
            var w = newWork();
            insertAt(i + 1, w);
            render();
            changed();
            focusRow(w.id);
        } else if (e.altKey && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
            e.preventDefault();
            move(id, e.key === 'ArrowUp' ? -1 : 1);
        } else if (e.altKey && e.key === 'ArrowRight') {
            e.preventDefault();
            toggleKind(id, 'w');
        } else if (e.altKey && e.key === 'ArrowLeft') {
            e.preventDefault();
            toggleKind(id, 's');
        }
    });

    document.querySelector('[data-tree-keys]').addEventListener('click', function () {
        App.treeKeys([['Enter', '아래에 새 줄'], ['Alt+→ · Alt+←', '작업으로 · 단계로 바꾸기'], ['손잡이 끌기 · Alt+↑↓', '순서 이동'], ['여러 줄 붙여넣기', '표로 가져오기'],
            ['단계 목표일 비움', '작업 일정에 맞춤, 작업이 없으면 미정'], ['작업 담당 비움', '과제 담당'],
            ['작업 막대 끌기', '시작·종료 이동'], ['단계 막대 오른쪽 끝 끌기', '목표일 변경']]);
    });
    App.onResize(ganttBox.parentNode, renderGantt);

    document.getElementById('tree-add-stage').addEventListener('click', function () {
        var s = newStage();
        rows.push(s);
        render();
        changed();
        focusRow(s.id);
    });

    // ── 출발점 ──
    async function confirmReplace() {
        if (pristine || !rows.length) return true;
        return App.confirm({ title: '표 바꾸기', message: '지금 표에서 고친 내용이 사라짐. 바꾸기?', verb: '바꾸기' });
    }

    function needCategory() {
        if (categoryId()) return false;
        App.toast('유형을 먼저 선택', 'error');
        return true;
    }

    async function loadTemplates() {
        var cat = categoryId();
        if (!cat) return;
        try {
            var r = await App.get(url('Templates', q({ categoryId: cat })));
            templateSel.innerHTML = r.templates.map(function (t) {
                return '<option value="' + (t.id == null ? '' : t.id) + '">' + esc(t.name) + ' (단계 ' + t.stages + ' · 작업 ' + t.works + ')</option>';
            }).join('');
        } catch (err) {
            templateSel.innerHTML = '<option value="">기본 단계</option>';
        }
    }

    async function fillTemplate() {
        var cat = categoryId();
        if (!cat) return;
        var opt = templateSel.options[templateSel.selectedIndex];
        try {
            var r = await App.get(url('TemplateRows', q({ categoryId: cat, setId: templateSel.value, start: startValue(), locationId: locationInput.value })));
            setRows(fromPreview(r.rows.preview), '템플릿 \'' + (opt ? opt.textContent.replace(/\s*\(단계.*$/, '') : '기본 단계') + '\'');
            pristine = true;
        } catch (err) { App.toast(err.message, 'error'); }
    }

    document.getElementById('tree-fill').addEventListener('click', function (e) {
        if (needCategory()) return;
        App.busy(e.currentTarget, async function () { if (await confirmReplace()) await fillTemplate(); });
    });

    document.getElementById('tree-clear').addEventListener('click', async function () {
        if (!(await confirmReplace())) return;
        setRows([newStage()], '');
        pristine = false;
        focusRow(rows[0].id);
    });

    document.getElementById('tree-similar').addEventListener('click', function () {
        if (needCategory()) return;
        var timer = null;
        App.sheet({
            title: '비슷한 과제에서 가져오기',
            wide: true,
            html: '<label class="field"><span class="label">과제 찾기</span><input name="q" type="search" placeholder="과제명 일부 (비우면 같은 유형의 최근 과제)" autocomplete="off" /></label>' +
                '<div class="similar-list" data-similar></div>' +
                '<p class="hint">단계·작업 이름과 담당, 기간·선행을 가져오고 날짜는 지금 착수일에 맞춰 근무일로 옮김(복제와 같은 규칙). 선행은 \'끝나면 시작\'으로 가져옴</p>',
            onOpen: function (f, sheet) {
                var list = f.querySelector('[data-similar]');
                async function search() {
                    try {
                        var r = await App.get(url('Similar', q({ categoryId: categoryId(), q: f.elements.q.value })));
                        list.innerHTML = r.projects.length ? r.projects.map(function (p) {
                            return '<button type="button" class="similar-item" data-source="' + p.id + '"><span class="similar-title">' + esc(p.title) + '</span>' +
                                '<span class="hint">' + esc(p.category) + ' · ' + esc(p.state) + ' · 착수 ' + esc(p.startDate) + ' · 단계 ' + p.stages + ' · 작업 ' + p.works + '</span></button>';
                        }).join('') : '<p class="column-empty">찾은 과제 없음</p>';
                    } catch (err) { sheet.setError(err.message); }
                }
                f.elements.q.addEventListener('input', function () { clearTimeout(timer); timer = setTimeout(search, 300); });
                f.elements.q.addEventListener('keydown', function (e) { if (e.key === 'Enter') e.preventDefault(); });
                list.addEventListener('click', async function (e) {
                    var b = e.target.closest('[data-source]');
                    if (!b) return;
                    if (!(await confirmReplace())) return;
                    try {
                        var r = await App.get(url('ProjectRows', q({ categoryId: categoryId(), sourceId: b.dataset.source, start: startValue() })));
                        setRows(fromPreview(r.rows.preview), '\'' + b.querySelector('.similar-title').textContent + '\' 에서 가져옴');
                        pristine = false;
                        sheet.close();
                    } catch (err) { sheet.setError(err.message); }
                });
                search();
                if (!App.isMobile()) f.elements.q.focus();
            }
        });
    });

    function openPaste(initial) {
        if (needCategory()) return;
        App.sheet({
            title: '표 붙여넣기',
            wide: true,
            primary: '표로 가져오기',
            html: '<label class="field" data-field="text"><span class="label">Excel·CSV 내용</span>' +
                '<textarea name="text" rows="10" spellcheck="false" placeholder="' + esc(COLS.join(',')) + '"></textarea></label>' +
                '<div class="inline-btns"><button type="button" class="btn small" data-paste-sample>' + icon('copy') + '샘플 CSV 복사</button>' +
                '<a class="btn small" data-paste-download href="' + url('PasteSample', q({ categoryId: categoryId(), start: startValue(), download: 'true' })) + '" download>' + icon('download') + '샘플 CSV 파일</a></div>' +
                '<p class="hint">칸: ' + esc(COLS.join(' · ')) + '. 쉼표나 TAB, 한 줄에 하나. 작업명이 비면 단계 줄(목표 종료 = 단계 목표일, 동시에 글자 = 앞 단계와 동시), 있으면 그 단계의 작업. ' +
                '가져온 뒤 표에서 고칠 수 있음. 지금 표는 바뀜</p>',
            onOpen: function (f, sheet) {
                if (initial) f.elements.text.value = initial;
                f.querySelector('[data-paste-sample]').addEventListener('click', function (e) {
                    App.busy(e.currentTarget, async function () {
                        try {
                            var r = await App.get(url('PasteSample', q({ categoryId: categoryId(), start: startValue() })));
                            if (await App.copyText(r.text)) App.toast('샘플 CSV 복사 완료. Excel 에서 수정한 뒤 붙여넣기');
                            else { f.elements.text.value = r.text; App.toast('클립보드를 쓸 수 없어 샘플을 입력칸에 넣음'); }
                        } catch (err) { sheet.setError(err.message); }
                    });
                });
                if (!App.isMobile()) f.elements.text.focus();
            },
            onSubmit: async function (f) {
                var text = f.elements.text.value;
                if (!text.trim()) { var bad = new Error('붙여넣을 내용 넣기'); bad.field = 'text'; throw bad; }
                var r = await App.post(url('PastePreview'), { categoryId: categoryId(), startDate: startValue() || null, text: text });
                // 읽지 못한 값(날짜 형식 등)은 표로 옮기면 사라지므로, 붙여 넣은 글에서 고치게 한다
                var issues = [];
                r.preview.stages.concat(r.preview.works).forEach(function (x) {
                    (x.issues || []).forEach(function (i) { issues.push({ line: x.line, text: (i.column ? i.column + ' ' : '') + i.message }); });
                });
                if (issues.length) {
                    issues.sort(function (a, b) { return a.line - b.line; });
                    var msg = issues.slice(0, 5).map(function (i) { return i.line + '번째 줄: ' + i.text; }).join(' / ') +
                        (issues.length > 5 ? ' 외 ' + (issues.length - 5) + '건' : '');
                    var e = new Error('고칠 줄이 있음. ' + msg); e.field = 'text'; throw e;
                }
                if (!(await confirmReplace())) return false;
                setRows(fromPreview(r.preview), '붙여넣은 표');
                pristine = false;
            }
        });
    }
    document.getElementById('tree-paste').addEventListener('click', function () { openPaste(null); });

    // 표 안에 여러 줄을 붙여 넣으면(Excel 에서 복사) 붙여넣기 창으로 넘긴다
    bodyEl.addEventListener('paste', function (e) {
        var text = (e.clipboardData || window.clipboardData).getData('text');
        if (!text || (text.indexOf('\n') < 0 && text.indexOf('\t') < 0)) return;
        e.preventDefault();
        openPaste(text);
    });

    // 유형·착수일·위치가 바뀌면: 템플릿 목록을 다시 받고, 고치지 않은 표는 다시 채운다
    form.querySelectorAll('input[name="Form.CategoryId"]').forEach(function (r) {
        r.addEventListener('change', async function () {
            await loadTemplates();
            if (pristine) await fillTemplate(); else preview(false);
        });
    });
    var refillTimer = null;
    function refillSoon() {
        clearTimeout(refillTimer);
        refillTimer = setTimeout(function () { if (pristine && rows.length) fillTemplate(); else if (rows.length) preview(false); }, 400);
    }
    startInput.addEventListener('change', refillSoon);
    document.getElementById('cascade').addEventListener('change', function () { if (pristine && rows.length) refillSoon(); });

    // 제출: 단계가 없거나, 확인한 표에 문제가 남아 있으면 먼저 알린다(서버도 같은 검사로 거절한다)
    form.addEventListener('submit', function (e) {
        pasteText.value = toText();
        if (!rows.length) {
            e.preventDefault();
            App.toast('단계를 하나 이상 넣기', 'error');
            return;
        }
        if (summary && previewedText === pasteText.value && summary.errorCount) {
            e.preventDefault();
            var bad = bodyEl.querySelector('.row-bad') || statusEl;
            bad.scrollIntoView({ block: 'center' });
            App.toast('표에 문제 있는 줄 ' + summary.errorCount + '개가 있음. 고친 뒤 등록', 'error');
        }
    });

    // 처음: 오류로 다시 그린 화면이면 보냈던 표를 다시 펼치고, 아니면 유형이 골라져 있을 때 기본 단계로 채운다
    (async function init() {
        render();
        if (categoryId()) await loadTemplates();
        if (pasteText.value.trim() && categoryId()) {
            try {
                var r = await App.post(url('PastePreview'), { categoryId: categoryId(), startDate: startValue() || null, text: pasteText.value });
                setRows(fromPreview(r.preview), '');
                pristine = false;
            } catch (err) { /* 표를 되살리지 못하면 빈 표 */ }
        } else if (categoryId()) await fillTemplate();
        if (titleInput && categoryId() && auto) suggest();
    })();
})();
