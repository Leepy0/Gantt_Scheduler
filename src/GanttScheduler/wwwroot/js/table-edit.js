// 상세 '표 편집': 등록 화면과 같은 단계·작업 트리 표로 여러 단계·작업을 고치고 한 번에 저장한다(사용자 요청 — 단계·작업 편집 간소화 A안).
// 근무일·작업 기준 목표일·간격·이름만 적은 새 작업의 일정·저장이 거절될 이유는 서버 미리보기(?handler=TablePreview)가 준다 — 화면은 날짜를 계산하지 않는다.
// 진행(진행률·실적·체크리스트·완료일)은 표에 넣지 않는다 — 기존 시트에서 한다. detail.js 가 ctx 를 넘겨 그린다:
// { host, project(), api(handler, body), url(handler), me, reasons, needsReason() }
(function () {
    'use strict';

    var esc = App.esc, icon = App.icon;
    var ctx = null;
    var rows = [];          // { k:'s'|'w', key, id, version, name, end, par | owner, start, links, fitBase, progress, sug }
    //                         links: 선행 [{ id: 줄 key, type, lag }], fitBase: 선행을 고르기 전 일정 { start, end } — 있는 동안 서버가 선행에 맞춘 날짜를 채운다
    var base = {};          // key → 연 때의 값 (바뀐 칸 표시·저장할 줄 고르기)
    var deleted = { stages: [], works: [] };
    var calc = {};          // key → 서버 미리보기 줄 { workDays, target, auto, gap, from, issues, suggestStart, suggestEnd }
    var summary = null;     // 서버 미리보기 요약 { errorCount, needsReason, pushed, newOwners }
    var seq = 1;
    var saving = false;
    var timer = null, previewSeq = 0;
    var els = {};

    function stageIndex(i) { for (; i >= 0; i--) if (rows[i].k === 's') return i; return -1; }
    function stageKeyAt(i) { var s = stageIndex(i); return s >= 0 ? rows[s].key : null; }
    function indexOf(key) { for (var i = 0; i < rows.length; i++) if (rows[i].key === key) return i; return -1; }
    function byKey(key) { var i = indexOf(key); return i < 0 ? null : rows[i]; }
    function blockEnd(i) { var e = i + 1; while (e < rows.length && rows[e].k === 'w') e++; return e; }
    function md(d) { return d ? d.slice(5) : ''; }

    // ── 과제 → 표 ──
    function build() {
        var P = ctx.project();
        rows = []; base = {}; deleted = { stages: [], works: [] }; calc = {}; summary = null;
        var incoming = {};
        (P.links || []).forEach(function (l) { (incoming[l.to] = incoming[l.to] || []).push(l); });
        P.stages.forEach(function (s) {
            rows.push({ k: 's', key: 's' + s.id, id: s.id, version: s.version, name: s.name,
                end: s.autoTarget && s.works.length ? '' : (s.targetDate || ''), par: !!s.parallel, done: !!s.completedDate });
            s.works.forEach(function (w) {
                var inc = incoming[w.id] || [];
                rows.push({ k: 'w', key: 'w' + w.id, id: w.id, version: w.version, name: w.title, owner: w.owner || '',
                    start: w.planStart, end: w.planEnd, links: inc.map(function (l) { return { id: 'w' + l.from, type: l.type || 'fs', lag: l.lag || 0 }; }), progress: w.progress, started: !!w.actualStart });
                calc['w' + w.id] = { workDays: w.planWorkDays, issues: [] };
            });
        });
        rows.forEach(function (r, i) { base[r.key] = values(r, i); });
    }

    // 연결 묶음을 견줄 수 있는 글로 (고른 순서는 상관없다)
    function linksKey(links) { return (links || []).map(function (l) { return l.id + ':' + l.type + ':' + l.lag; }).sort().join(','); }
    function values(r, i) {
        return r.k === 's' ? { name: r.name, end: r.end, par: !!r.par }
            : { name: r.name, owner: r.owner, start: r.start, end: r.end, links: linksKey(r.links), stage: stageKeyAt(i) };
    }
    function differs(r, i, field) {
        var b = base[r.key];
        if (!b) return true;
        var v = values(r, i);
        return field ? String(v[field] == null ? '' : v[field]) !== String(b[field] == null ? '' : b[field])
            : Object.keys(v).some(function (f) { return String(v[f] == null ? '' : v[f]) !== String(b[f] == null ? '' : b[f]); });
    }
    function stageOrderChanged() {
        var now = rows.filter(function (r) { return r.k === 's' && r.id; }).map(function (r) { return r.id; });
        var was = ctx.project().stages.map(function (s) { return s.id; }).filter(function (id) { return now.indexOf(id) >= 0; });
        return now.join(',') !== was.join(',');
    }
    function changeCount() {
        var n = deleted.stages.length + deleted.works.length + (stageOrderChanged() ? 1 : 0);
        rows.forEach(function (r, i) { if (!r.id || differs(r, i)) n++; });
        return n;
    }
    function dirty() { return changeCount() > 0; }

    // ── 표 → 서버 ──
    // forPreview: 선행을 고른 줄은 고르기 전 일정을 보내 서버가 맞춘 일정을 다시 받는다. 저장은 화면에 채워진 날짜 그대로
    function payload(forPreview) {
        var stages = [], works = [];
        rows.forEach(function (r, i) {
            if (r.k === 's') stages.push({ key: r.key, id: r.id || null, version: r.version || null, name: r.name, targetDate: r.end || null, parallel: !!r.par, changed: !r.id || differs(r, i) });
            else {
                var fit = forPreview && r.fitBase;
                works.push({ key: r.key, id: r.id || null, version: r.version || null, stageKey: stageKeyAt(i), title: r.name, owner: r.owner,
                planStart: (fit ? fit.start : r.start) || null, planEnd: (fit ? fit.end : r.end) || null, fit: !!fit,
                links: r.links.map(function (l) { return { key: l.id, type: l.type, lagDays: l.lag }; }), changed: !r.id || differs(r, i) });
            }
        });
        return { projectId: ctx.project().id, stages: stages, works: works, deletedStages: deleted.stages, deletedWorks: deleted.works };
    }

    // ── 그리기 ──
    function nameOf(key) { var x = byKey(key); return x ? x.name || '(이름 없음)' : ''; }
    function linkCell(r) { return LinkPicker.chips(r.links, nameOf, true) + icon('down'); }
    function linkTitle(r) { return r.links.length ? '선행: ' + LinkPicker.text(r.links, nameOf) : '선행 선택'; }
    // 선행 칸을 누르면 선택기를 연다. 이 표의 작업(새 줄 포함)이 후보다
    function openLinks(btn, r) {
        var items = [], stage = null;
        rows.forEach(function (x) {
            if (x.k === 's') { stage = x; return; }
            if (x.key !== r.key) items.push({ id: x.key, title: x.name || '(이름 없음)', group: stage ? stage.name || '(단계명 없음)' : '', dates: x.start && x.end ? md(x.start) + '~' + md(x.end) : '' });
        });
        var home = byKey(stageKeyAt(indexOf(r.key)));
        LinkPicker.open(btn, { items: items, group: home ? home.name || '(단계명 없음)' : '', links: r.links, onChange: function (links) {
            r.links = links;
            // 이름만 적은 새 줄은 처음 일정을 다시 제안받고, 날짜가 있는 줄은 선행과 겹칠 때만 뒤로 옮긴다
            if (r.sug) { r.start = ''; r.end = ''; }
            else if (!r.fitBase && r.start && r.end) r.fitBase = { start: r.start, end: r.end };
            updateCalc();
            changed();
        } });
    }
    // 선행에 맞춰 옮긴 줄 안내 (서버 계산: fitted, 단계 목표일을 넘는 일수 overStage)
    function fitHtml(r) {
        var c = calc[r.key];
        if (!r.fitBase || !c || !c.fitted) return '';
        return '<tr class="tree-fit" data-fit-for="' + r.key + '"><td colspan="7"><p class="fit-note">' + icon('link') + '<span>선행에 맞춰 ' + md(r.fitBase.start) + '~' + md(r.fitBase.end) +
            ' → <b>' + md(r.start) + '~' + md(r.end) + '</b> 이동</span>' + (c.overStage > 0 ? '<span class="chip warn">단계 목표일보다 ' + c.overStage + '일 늦음</span>' : '') + '</p></td></tr>';
    }
    function cls(r, i, field) { return !r.id ? ' class="new"' : differs(r, i, field) ? ' class="chg"' : ''; }
    function issuesHtml(r) {
        var c = calc[r.key];
        if (!c || !c.issues || !c.issues.length) return '';
        return '<tr class="row-bad-detail" data-issue-for="' + r.key + '"><td colspan="7">' + c.issues.map(function (x) {
            return '<p class="form-error row-issue">' + icon('alert') + '<span>' + (x.column ? '<b>' + esc(x.column) + '</b> ' : '') + esc(x.message) + '</span></p>';
        }).join('') + '</td></tr>';
    }
    function gapHtml(c) { return c && c.gap != null ? (c.gap < 0 ? '<span class="warn">' + c.gap + '</span>' : '+' + c.gap) : ''; }
    function stageHint(r) {
        var c = calc[r.key] || {};
        if (r.end) return '';
        return '<span class="tree-calc">' + (c.target ? '작업 기준 ' + md(c.target) : '미정') + '</span>';
    }
    function actions(r, i) {
        return '<td class="tree-act">' +
            (r.k === 's' ? '<button type="button" class="btn icon small ghost" data-act="add-work" aria-label="작업 추가" title="작업 추가">' + icon('plus') + '</button>' : '') +
            '<button type="button" class="btn icon small ghost" data-act="remove" aria-label="삭제" title="삭제">' + icon('x') + '</button></td>';
    }

    function render() {
        if (!ctx) return;
        LinkPicker.close();
        var html = '';
        rows.forEach(function (r, i) {
            var c = calc[r.key] || {};
            var bad = c.issues && c.issues.length ? ' row-bad' : '';
            if (r.k === 's') {
                html += '<tr class="tree-stage' + bad + '" data-key="' + r.key + '">' +
                    '<td class="tree-name"><div class="tree-name-in">' + App.dragGrip() + '<input data-f="name"' + cls(r, i, 'name') + ' value="' + esc(r.name) + '" placeholder="단계명" aria-label="단계명" maxlength="50" /></div>' +
                    (r.done ? '<span class="tree-calc">' + icon('check') + '완료 단계</span>' : '') + '</td>' +
                    '<td class="muted">—</td><td class="muted">—</td>' +
                    '<td><input type="date" data-f="end"' + cls(r, i, 'end') + ' value="' + esc(r.end) + '" aria-label="단계 목표일" title="비우면 작업 일정에 맞춤" />' + stageHint(r) + '</td>' +
                    '<td class="num tree-calc" data-gap>' + gapHtml(c) + '</td>' +
                    '<td>' + (stageIndexOfFirst() !== i ? '<label class="check tree-par"><input type="checkbox" data-f="par"' + (r.par ? ' checked' : '') + ' />앞 단계와 동시</label>' : '') + '</td>' +
                    actions(r, i) + '</tr>';
            } else {
                html += '<tr class="tree-work' + bad + '" data-key="' + r.key + '">' +
                    '<td class="tree-name"><div class="tree-name-in">' + App.dragGrip() + '<input data-f="name"' + cls(r, i, 'name') + ' value="' + esc(r.name) + '" placeholder="작업명 (Enter: 아래에 새 작업)" aria-label="작업명" maxlength="200" /></div>' +
                    (r.started ? '<span class="tree-calc">진행 ' + r.progress + '%</span>' : '') + '</td>' +
                    '<td><input data-f="owner"' + cls(r, i, 'owner') + ' value="' + esc(r.owner) + '" list="dl-users" placeholder="담당" aria-label="담당" maxlength="50" autocomplete="off" /></td>' +
                    '<td><input type="date" data-f="start" data-range-start="plan"' + cls(r, i, 'start') + ' value="' + esc(r.start || '') + '" aria-label="목표 시작" /></td>' +
                    '<td><input type="date" data-f="end" data-range-end="plan"' + cls(r, i, 'end') + ' value="' + esc(r.end || '') + '" aria-label="목표 종료" /></td>' +
                    '<td class="num"><input type="number" data-f="days" min="1" max="999" inputmode="numeric" value="' + (c.workDays != null ? c.workDays : '') + '" aria-label="근무일" /></td>' +
                    '<td><button type="button" data-links class="lp-cell' + (!r.id ? ' new' : differs(r, i, 'links') ? ' chg' : '') + '" aria-haspopup="dialog" aria-label="선행 작업" title="' + esc(linkTitle(r)) + '">' + linkCell(r) + '</button></td>' +
                    actions(r, i) + '</tr>';
            }
            html += issuesHtml(r) + (r.k === 'w' ? fitHtml(r) : '');
            // 단계 묶음 끝: 이름만 적어 작업을 더하는 줄
            var next = rows[i + 1];
            if (!next || next.k === 's') {
                var sk = stageKeyAt(i);
                html += '<tr class="tree-add"><td colspan="7"><button type="button" class="btn small ghost" data-add-end="' + sk + '">' + icon('plus') + '작업 추가</button></td></tr>';
            }
        });
        if (!rows.length) html = '<tr class="tree-empty"><td colspan="7">단계 없음. \'단계 추가\' 누르기</td></tr>';
        els.body.innerHTML = html;
        renderBar();
        renderGantt();
    }
    function stageIndexOfFirst() { for (var i = 0; i < rows.length; i++) if (rows[i].k === 's') return i; return -1; }

    // 입력 중인 칸의 커서를 지키려고, 미리보기가 오면 계산 칸만 바꾼다
    function updateCalc() {
        rows.forEach(function (r, i) {
            var tr = els.body.querySelector('tr[data-key="' + r.key + '"]');
            if (!tr) return;
            var c = calc[r.key] || {};
            tr.classList.toggle('row-bad', !!(c.issues && c.issues.length));
            var old = els.body.querySelector('tr[data-issue-for="' + r.key + '"]');
            if (old) old.remove();
            var oldFit = els.body.querySelector('tr[data-fit-for="' + r.key + '"]');
            if (oldFit) oldFit.remove();
            var issue = issuesHtml(r) + (r.k === 'w' ? fitHtml(r) : '');
            if (issue) tr.insertAdjacentHTML('afterend', issue);
            if (r.k === 'w') {
                var days = tr.querySelector('[data-f=days]');
                if (document.activeElement !== days) days.value = c.workDays != null ? c.workDays : '';
                ['start', 'end'].forEach(function (f) {
                    var el = tr.querySelector('[data-f=' + f + ']');
                    if (document.activeElement !== el && el.value !== (r[f] || '')) el.value = r[f] || '';
                });
                var lp = tr.querySelector('[data-links]');
                lp.innerHTML = linkCell(r);
                lp.title = linkTitle(r);
                lp.classList.toggle('chg', !!r.id && differs(r, i, 'links'));
            } else {
                var endCell = tr.children[3];
                var hint = endCell.querySelector('.tree-calc');
                if (hint) hint.remove();
                endCell.insertAdjacentHTML('beforeend', stageHint(r));
                tr.querySelector('[data-gap]').innerHTML = gapHtml(c);
            }
            tr.querySelectorAll('[data-f]').forEach(function (el) {
                var f = el.dataset.f;
                if (f === 'days' || f === 'par') return;
                el.classList.toggle('new', !r.id);
                el.classList.toggle('chg', !!r.id && differs(r, i, f));
            });
        });
        renderBar();
        renderGantt();
    }

    function renderBar() {
        var n = changeCount();
        // 바꾼 것이 없으면 저장 바가 표를 가리지 않게 숨긴다
        els.bar.hidden = !n && !(summary && summary.errorCount) && !saving;
        var html = '<span class="chip' + (n ? ' accent' : '') + '" data-table-count>변경 ' + n + '건</span>';
        if (summary && summary.errorCount) html += '<span class="chip alarm" data-table-errors>' + icon('alert') + '문제 ' + summary.errorCount + '줄</span>';
        if (summary && summary.pushed && summary.pushed.length)
            html += '<span class="hint" data-table-pushed>함께 밀림: ' + esc(summary.pushed.slice(0, 3).join(', ')) + (summary.pushed.length > 3 ? ' 외 ' + (summary.pushed.length - 3) + '건' : '') + '</span>';
        if (summary && summary.newOwners && summary.newOwners.length)
            html += '<span class="hint">새 사용자 등록: ' + esc(summary.newOwners.join(', ')) + '</span>';
        els.status.innerHTML = html;
        var needReason = !!(summary && summary.needsReason);
        els.reason.hidden = !needReason;
        els.save.disabled = !n || saving;
        els.reset.disabled = !n || saving;
    }

    // ── 간트 미리보기: 점선 = 연 때 일정, 파랑 = 바꾼 일정. 막대를 끌면 표의 날짜가 바뀐다 ──
    function renderGantt() {
        if (!window.Gantt || !els.gantt) return;
        var g = [];
        rows.forEach(function (r, i) {
            var c = calc[r.key] || {};
            var b = base[r.key];
            if (r.k === 's') {
                var target = r.end || c.target;
                var from = c.from;
                for (var j = i + 1; j < rows.length && rows[j].k === 'w'; j++) if (rows[j].start && (!from || rows[j].start < from)) from = rows[j].start;
                var bars = [];
                if (target && from) bars.push({ from: from > target ? target : from, to: target, top: 14, h: 16, cls: differs(r, i, 'end') ? 'done' : 'plan', kind: 'plan',
                    title: (r.name || '단계') + ' 목표 ' + target, drag: r.end || j === i + 1 ? 'end' : null });
                g.push({ key: r.key, cls: 'stage', title: r.name || '(단계명 없음)', sub: target ? '목표 ' + md(target) + (r.end ? '' : ' (작업 기준)') : '목표일 미정', height: 44, bars: bars, data: { key: r.key } });
            } else {
                var wb = [];
                var moved = r.id && b && (b.start !== r.start || b.end !== r.end);
                if (moved && b.start && b.end) wb.push({ from: b.start, to: b.end, top: 12, h: 14, cls: 'ghost', title: '연 때 일정 ' + b.start + ' ~ ' + b.end });
                if (r.start && r.end && r.start <= r.end) wb.push({ from: r.start, to: r.end, top: 12, h: 14, cls: moved || !r.id ? 'done' : 'plan', drag: 'move', kind: 'workPlan',
                    title: (r.name || '작업') + ' ' + r.start + ' ~ ' + r.end + (c.workDays != null ? ' (근무일 ' + c.workDays + '일)' : '') });
                g.push({ key: r.key, cls: 'work', title: (r.id ? '' : '[새] ') + (r.name || '(작업명 없음)'), sub: r.owner || '', height: 38, bars: wb, data: { key: r.key } });
            }
        });
        els.ganttBox.hidden = !g.some(function (x) { return x.bars.length; });
        if (els.ganttBox.hidden) return;
        Gantt.render(els.gantt, {
            rows: g, today: App.today, zoom: 'week', corner: '단계 · 작업', keepScroll: true,
            onRowClick: function (x) { focus(x.data.key); },
            onBarDrag: function (x, bar, range) {
                var r = byKey(x.data.key);
                if (!r) return;
                if (r.k === 'w') { r.start = range.from; r.end = range.to; r.sug = false; r.fitBase = null; } else r.end = range.to;
                render();
                changed();
            }
        });
    }

    // ── 서버 미리보기 ──
    function changed() { clearTimeout(timer); timer = setTimeout(preview, 400); renderBar(); }

    async function preview() {
        clearTimeout(timer);
        if (!ctx || !rows.length) return;
        var my = ++previewSeq;
        try {
            var r = await App.post(ctx.url('TablePreview'), payload(true));
            if (my !== previewSeq) return;
            summary = r.preview;
            calc = {};
            var refill = false;
            r.preview.rows.forEach(function (x) {
                calc[x.key] = x;
                // 이름만 적은 새 작업: 서버가 제안한 일정을 채운다(선행·순서를 바꾸면 다시 받는다)
                var row = byKey(x.key);
                if (row && row.k === 'w' && !row.start && !row.end && x.suggestStart) { row.start = x.suggestStart; row.end = x.suggestEnd; row.sug = true; refill = true; }
                else if (row && row.k === 'w' && row.fitBase && x.suggestStart) { row.start = x.suggestStart; row.end = x.suggestEnd; }
            });
            updateCalc();
            if (refill) preview();
        } catch (err) {
            if (my !== previewSeq) return;
            els.status.innerHTML = '<p class="form-error">' + icon('alert') + '<span>' + esc(err.message) + '</span></p>';
        }
    }

    // ── 편집 ──
    function focus(key, field) {
        var el = els.body.querySelector('tr[data-key="' + key + '"] [data-f="' + (field || 'name') + '"]');
        if (el) { el.focus(); if (el.select && field !== 'name') el.select(); }
    }
    function newWork(after, stageKey) {
        // 이어서 적는 작업: 바로 위 작업이 끝나면 시작, 담당은 위 작업과 같게 — 날짜는 서버가 제안한다
        return { k: 'w', key: 'n' + (seq++), name: '', owner: after && after.k === 'w' ? after.owner : ctx.me, start: '', end: '',
            links: after && after.k === 'w' ? [{ id: after.key, type: 'fs', lag: 0 }] : [], sug: true, stageKey: stageKey };
    }
    function addWorkAt(index, after) {
        var w = newWork(after);
        rows.splice(index, 0, w);
        render();
        changed();
        focus(w.key);
        return w;
    }
    function addWorkEnd(stageKey) {
        var si = indexOf(stageKey);
        var end = blockEnd(si);
        return addWorkAt(end, end - 1 > si ? rows[end - 1] : null);
    }
    function addStage() {
        var s = { k: 's', key: 'n' + (seq++), name: '', end: '', par: false };
        rows.push(s);
        render();
        changed();
        focus(s.key);
    }
    // 이전 기능(작업 버튼): 지금 진행 중인 단계 끝에 새 작업
    function addWork() {
        var P = ctx.project();
        var cur = P.stages.filter(function (s) { return !s.completedDate; })[0];
        var key = cur ? 's' + cur.id : null;
        if (!key || indexOf(key) < 0) { var last = rows.filter(function (r) { return r.k === 's'; }).pop(); key = last && last.key; }
        if (!key) { App.toast('단계를 먼저 추가', 'error'); return; }
        addWorkEnd(key);
    }

    function move(key, dir) {
        var i = indexOf(key);
        var r = rows[i];
        if (r.k === 'w') {
            var j = i + dir;
            if (j < 1 || j >= rows.length) return;
            rows[i] = rows[j]; rows[j] = r;
        } else {
            var e = blockEnd(i), block = rows.slice(i, e);
            if (dir < 0) {
                var p = stageIndex(i - 1);
                if (p < 0) return;
                rows.splice(i, block.length);
                Array.prototype.splice.apply(rows, [p, 0].concat(block));
            } else {
                if (e >= rows.length) return;
                var ne = blockEnd(e), next = rows.slice(e, ne);
                rows.splice(i, block.length + next.length);
                Array.prototype.splice.apply(rows, [i, 0].concat(next, block));
            }
        }
        if (r.k === 'w' && r.sug) { r.start = ''; r.end = ''; }
        render();
        changed();
        focus(key);
    }

    async function remove(key) {
        var i = indexOf(key);
        var r = rows[i];
        if (r.k === 's') {
            var e = blockEnd(i), works = e - i - 1;
            if (r.id && works > 0 && !(await App.confirm({ title: '단계 삭제', message: '\'' + (r.name || '단계') + '\' 단계와 작업 ' + works + '건 삭제(저장할 때)', verb: '삭제' }))) return;
            var gone = rows.splice(i, e - i);
            gone.forEach(function (x) {
                if (x.k === 's' && x.id) deleted.stages.push({ id: x.id, version: x.version });
                // 단계와 함께 지울 작업은 따로 보내지 않는다(서버가 단계와 함께 지운다). 다른 단계에서 옮겨 온 작업은 따로 지운다
                else if (x.k === 'w' && x.id && !(base[x.key] && base[x.key].stage === r.key)) deleted.works.push({ id: x.id, version: x.version });
            });
            dropPreds(gone);
        } else {
            if (r.id && r.started && !(await App.confirm({ title: '작업 삭제', message: '\'' + r.name + '\' 은(는) 진행 ' + r.progress + '% 인 작업. 삭제(저장할 때)', verb: '삭제' }))) return;
            rows.splice(i, 1);
            if (r.id) deleted.works.push({ id: r.id, version: r.version });
            dropPreds([r]);
        }
        render();
        changed();
    }
    function dropPreds(gone) {
        var keys = gone.map(function (x) { return x.key; });
        rows.forEach(function (x) { if (x.links) x.links = x.links.filter(function (l) { return keys.indexOf(l.id) < 0; }); });
    }

    async function workEnd(start, days) {
        return (await App.get(ctx.url('WorkEnd') + '&start=' + encodeURIComponent(start) + '&days=' + days)).end;
    }

    function bindTable() {
        els.body.addEventListener('input', function (e) {
            var tr = e.target.closest('tr[data-key]');
            if (!tr) return;
            var r = byKey(tr.dataset.key), f = e.target.dataset.f;
            if (f !== 'name' && f !== 'owner') return;
            r[f] = e.target.value;
            e.target.classList.toggle('chg', !!r.id && differs(r, indexOf(r.key), f));
            changed();
        });
        els.body.addEventListener('change', async function (e) {
            var tr = e.target.closest('tr[data-key]');
            if (!tr) return;
            var r = byKey(tr.dataset.key), f = e.target.dataset.f, c = calc[r.key] || {};
            if (f === 'par') r.par = e.target.checked;
            else if (f === 'end') { r.end = e.target.value; r.sug = false; r.fitBase = null; }
            else if (f === 'start') {
                r.start = e.target.value; r.sug = false; r.fitBase = null;
                // 시작을 옮기면 근무일 기간을 지켜 종료를 서버가 다시 정한다 (기간 달력으로 시작·종료를 함께 고른 때는 고른 종료 그대로)
                if (r.k === 'w' && r.start && c.workDays && !e.dpRange) {
                    try { r.end = await workEnd(r.start, c.workDays); } catch (err) { /* 미리보기가 문제를 알린다 */ }
                }
            } else if (f === 'days') {
                var days = +e.target.value;
                if (!r.start || !(days >= 1)) return;
                try { r.end = await workEnd(r.start, days); r.sug = false; r.fitBase = null; } catch (err) { App.toast(err.message, 'error'); return; }
            } else return;
            updateCalc();
            changed();
        });
        // 손잡이 끌기로 순서 변경(단계는 딸린 작업과 함께). 날짜를 제안받던 새 작업은 자리가 바뀌면 다시 제안받는다
        App.treeDragSort(els.body, {
            attr: 'key', rows: function () { return rows; }, keyOf: function (r) { return r.key; },
            moved: function (r) {
                if (r.k === 'w' && r.sug) { r.start = ''; r.end = ''; }
                render();
                changed();
            }
        });
        els.body.addEventListener('click', function (e) {
            var lp = e.target.closest('[data-links]');
            if (lp) { openLinks(lp, byKey(lp.closest('tr[data-key]').dataset.key)); return; }
            var add = e.target.closest('[data-add-end]');
            if (add) { addWorkEnd(add.dataset.addEnd); return; }
            var b = e.target.closest('[data-act]');
            if (!b) return;
            var key = b.closest('tr[data-key]').dataset.key, act = b.dataset.act;
            if (act === 'remove') remove(key);
            else if (act === 'add-work') addWorkAt(indexOf(key) + 1, null);
        });
        els.body.addEventListener('keydown', function (e) {
            var tr = e.target.closest('tr[data-key]');
            if (!tr) return;
            var key = tr.dataset.key, i = indexOf(key), r = rows[i];
            if (e.key === 'Enter' && e.target.tagName === 'INPUT' && !e.isComposing) {
                e.preventDefault();
                // 단계 줄: 그 단계의 첫 작업, 작업 줄: 바로 아래에 이어지는 작업(선행 = 이 작업)
                addWorkAt(i + 1, r.k === 'w' ? r : null);
            } else if (e.altKey && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
                e.preventDefault();
                move(key, e.key === 'ArrowUp' ? -1 : 1);
            } else if (e.key === 'Delete' && e.ctrlKey) {
                e.preventDefault();
                remove(key);
            }
        });
        // Excel 에서 여러 줄을 복사해 작업명 칸에 붙여 넣으면 줄마다 작업 하나(칸: 작업명, 담당). 차례로 이어지게 선행을 잇는다
        els.body.addEventListener('paste', function (e) {
            var tr = e.target.closest('tr[data-key]');
            if (!tr || e.target.dataset.f !== 'name') return;
            var text = (e.clipboardData || window.clipboardData).getData('text');
            if (!text || text.indexOf('\n') < 0) return;
            var lines = text.split(/\r?\n/).map(function (l) { return l.split('\t'); }).filter(function (c) { return c[0] && c[0].trim(); });
            if (!lines.length) return;
            e.preventDefault();
            var i = indexOf(tr.dataset.key), r = rows[i];
            var at = i + 1, prev = r.k === 'w' ? r : null;
            // 비어 있는 새 줄에 붙여 넣으면 그 줄부터 채운다
            if (r.k === 'w' && !r.id && !r.name) { at = i; prev = i > 0 && rows[i - 1].k === 'w' ? rows[i - 1] : null; rows.splice(i, 1); }
            lines.forEach(function (c) {
                var w = newWork(prev);
                w.name = c[0].trim().slice(0, 200);
                if (c[1] && c[1].trim()) w.owner = c[1].trim().slice(0, 50);
                rows.splice(at++, 0, w);
                prev = w;
            });
            render();
            changed();
            App.toast('작업 ' + lines.length + '건 추가');
        });
    }

    // ── 저장·되돌리기 ──
    async function save() {
        LinkPicker.close();
        if (saving) return;
        if (rows.some(function (r) { return r.fitBase || r.sug; })) {      // 선행을 고르자마자 저장해도 맞춘 일정으로
            saving = true;
            try { await preview(); } finally { saving = false; }
        }
        if (summary && summary.errorCount) {
            var bad = els.body.querySelector('.row-bad');
            if (bad) bad.scrollIntoView({ block: 'center' });
            App.toast('문제 있는 줄 ' + summary.errorCount + '개. 고친 뒤 저장', 'error');
            return;
        }
        var body = payload();
        body.reason = els.reason.hidden ? null : els.reasonText.value;
        body.reasonCode = !els.reason.hidden && els.reasonCode && els.reasonCode.value ? +els.reasonCode.value : null;
        if (!els.reason.hidden && !body.reason.trim()) { els.reasonText.focus(); App.toast('변경 사유 입력', 'error'); return; }
        var n = changeCount();
        saving = true;
        renderBar();
        try {
            await ctx.api('SaveTable', body);
            saving = false;
            reset();
            App.toast('변경 ' + n + '건 저장 완료');
        } catch (err) {
            saving = false;
            if (err.data && err.data.conflict) { rebase(); App.toast('다른 사용자가 먼저 수정함. 최신 값 반영 후 내 변경 유지. 확인 후 다시 저장', 'error'); }
            else { App.toast(err.message, 'error'); renderBar(); }
        }
    }

    function reset() {
        build();
        els.reasonText.value = '';
        render();
        preview();
    }

    // 동시 수정(409) 뒤: 최신 과제로 다시 세우고, 다른 사람이 손대지 않은 줄에 한 내 변경·새 줄·삭제를 다시 얹는다.
    // 같은 줄을 둘 다 고쳤으면 최신 값을 두고(그 줄은 다시 고치게) 알린다
    function rebase() {
        var old = { rows: rows, base: base, deleted: deleted };
        build();
        var lost = [];
        old.rows.forEach(function (or, oi) {
            if (!or.id) return;
            var nr = byKey(or.key);
            if (!nr) { lost.push(or.name); return; }
            var ob = old.base[or.key];
            var v = or.k === 's' ? { name: or.name, end: or.end, par: !!or.par } : { name: or.name, owner: or.owner, start: or.start, end: or.end, links: linksKey(or.links) };
            var mine = Object.keys(v).some(function (f) { return String(v[f] == null ? '' : v[f]) !== String(ob[f] == null ? '' : ob[f]); });
            if (!mine) return;
            if (nr.version !== or.version) { lost.push(or.name); return; }
            Object.keys(v).forEach(function (f) { nr[f] = or[f]; });
            nr.fitBase = or.fitBase;
        });
        // 새 줄: 옛 표에서 바로 위에 있던 줄 뒤에 다시 넣는다
        old.rows.forEach(function (or, oi) {
            if (or.id) return;
            var at = -1;
            for (var j = oi - 1; j >= 0 && at < 0; j--) at = indexOf(old.rows[j].key);
            rows.splice(at < 0 ? rows.length : at + 1, 0, or);
        });
        // 그사이 없어진 작업을 가리키는 선행은 뺀다
        rows.forEach(function (r) { if (r.links) r.links = r.links.filter(function (l) { return !!byKey(l.id); }); });
        var P = ctx.project();
        var versions = {};
        P.stages.forEach(function (s) { versions['s' + s.id] = s.version; s.works.forEach(function (w) { versions['w' + w.id] = w.version; }); });
        old.deleted.stages.forEach(function (d) { if (versions['s' + d.id] === d.version) { var i = indexOf('s' + d.id); if (i >= 0) rows.splice(i, blockEnd(i) - i); deleted.stages.push(d); } });
        old.deleted.works.forEach(function (d) { if (versions['w' + d.id] === d.version) { var i = indexOf('w' + d.id); if (i >= 0) rows.splice(i, 1); deleted.works.push(d); } });
        render();
        preview();
        if (lost.length) App.toast('다른 사용자가 바꾼 줄은 최신 값으로 둠: ' + lost.slice(0, 3).join(', '), 'error');
    }

    // ── 화면 ──
    function mount(host) {
        host.innerHTML =
            '<div class="card table-edit">' +
            '<div class="table-edit-head"><span class="hint">Enter: 아래에 새 작업(앞 작업 뒤로 이어짐) · 이름만 적으면 일정 자동 · 손잡이 끌기·Alt+↑↓: 순서 · 여러 줄 붙여넣기 = 작업 여러 개 · 진행 입력은 간트·목록에서</span></div>' +
            '<div class="table-wrap"><table class="tree-table"><thead><tr><th>단계 / 작업</th><th>담당</th><th>시작</th><th>목표 종료</th><th class="num">근무일</th><th>선행 · 동시</th><th></th></tr></thead>' +
            '<tbody data-table-body></tbody></table></div>' +
            '<div class="tree-gantt" data-table-gantt-box hidden><div class="tree-gantt-head"><span class="label">간트 미리보기</span>' +
            '<span class="hint">점선: 연 때 일정 · 파랑: 바꾼 일정 · 막대 끌기: 날짜 변경</span></div><div class="gantt-host" data-table-gantt></div></div>' +
            '<div class="table-savebar" data-table-bar><div class="table-savebar-status" data-table-status aria-live="polite"></div>' +
            '<span class="table-reason" data-table-reason hidden><input data-reason-text maxlength="500" placeholder="변경 사유 (계획 일정 확정 후 필수, 1번만)" aria-label="변경 사유" />' +
            (ctx.reasons && ctx.reasons.length ? '<select data-reason-code aria-label="사유 분류"><option value="">분류 선택</option>' + ctx.reasons.map(function (x) { return '<option value="' + x.id + '">' + esc(x.name) + '</option>'; }).join('') + '</select>' : '') +
            '</span><span class="spacer"></span>' +
            '<button type="button" class="btn ghost" data-table-reset>되돌리기</button>' +
            '<button type="button" class="btn primary" data-table-save>' + icon('check') + '저장</button></div></div>';
        els = {
            bar: host.querySelector('[data-table-bar]'),
            body: host.querySelector('[data-table-body]'), gantt: host.querySelector('[data-table-gantt]'), ganttBox: host.querySelector('[data-table-gantt-box]'),
            status: host.querySelector('[data-table-status]'), reason: host.querySelector('[data-table-reason]'), reasonText: host.querySelector('[data-reason-text]'),
            reasonCode: host.querySelector('[data-reason-code]'), save: host.querySelector('[data-table-save]'), reset: host.querySelector('[data-table-reset]')
        };
        bindTable();
        els.save.addEventListener('click', save);
        els.reset.addEventListener('click', async function () {
            if (await App.confirm({ title: '되돌리기', message: '고친 내용 ' + changeCount() + '건 버림', verb: '되돌리기' })) reset();
        });
        window.addEventListener('beforeunload', function (e) { if (ctx && host.offsetParent && dirty()) { e.preventDefault(); e.returnValue = ''; } });
    }

    window.TableEdit = {
        // 보기를 열 때·과제가 다시 그려질 때. 고치는 중이면 표를 그대로 둔다(저장할 때 버전으로 동시 수정을 가린다)
        show: function (c) {
            var first = !ctx;
            ctx = c;
            if (first) mount(c.host);
            if (saving) return;
            if (first || !dirty()) { build(); render(); preview(); }
        },
        dirty: function () { return !!ctx && dirty(); },
        discard: function () { if (ctx) reset(); },
        addStage: function () { addStage(); },
        addWork: function () { addWork(); }
    };
})();
