// 프로젝트 상세: 묶인 과제의 간트. 과제 한 줄(단계 막대를 겹치지 않는 줄로 쌓은 요약) → 화살표로 단계 줄을 펼친다.
// 과제 간 단계 연결(StageLink)은 단계 막대끼리 잇고, 접힌 과제는 그 과제 줄 안의 단계 막대에 잇는다. 완료 목표일은 세로선.
// 판정(상태·지연·진행률·예상 종료·여유)은 모두 서버 값이다 — 여기서는 그리기만 한다
(function () {
    'use strict';

    var D = App.d;
    var data = App.data();
    var host = document.getElementById('gantt');
    var gid = data.group ? data.group.id : 0;
    var zoom = App.pref.get('group.zoom', 'week');
    if (zoom !== 'day' && zoom !== 'week') zoom = 'week';
    var open = {};
    (App.pref.get('group.open.' + gid, '') || '').split(',').forEach(function (k) { if (k) open[k] = true; });
    var gantt = null;

    var MAX_LANES = 4;
    var lane = { planTop: 8, planH: 18, actTop: 30, actH: 12 };
    var LANE_H = 26;
    var stageLane = { planTop: 6, planH: 14, actTop: 22, actH: 8 };

    function laneAt(k, count) {
        if (count <= 1) return lane;
        var top = 4 + k * LANE_H;
        return { planTop: top, planH: 15, actTop: top + 16, actH: 6 };
    }

    // 단계를 앞 단계와 겹치지 않는 첫 줄에 놓는다(대시보드 간트와 같은 쌓기 — 동시 진행 단계가 서로 가리지 않게)
    function packLanes(stages) {
        var lanes = [];
        return stages.map(function (s, i) {
            var span = null;
            Gantt.stageBars(s, i, lane, false).forEach(function (b) {
                var f = D.num(b.from), t = D.num(b.to);
                span = span ? { from: Math.min(span.from, f), to: Math.max(span.to, t) } : { from: f, to: t };
            });
            if (!span) return 0;
            var k = -1;
            for (var j = 0; j < lanes.length && k < 0; j++) { if (lanes[j] < span.from) k = j; }
            if (k < 0 && lanes.length < MAX_LANES) { k = lanes.length; lanes.push(-Infinity); }
            if (k < 0) k = 0;
            lanes[k] = Math.max(lanes[k], span.to);
            return k;
        });
    }

    // 막대 중 목표 막대를 그 단계의 연결 끝점으로 등록한다(목표가 없으면 실행 막대)
    function anchor(bars, key) {
        var b = bars.filter(function (x) { return x.kind === 'plan'; })[0] || bars[0];
        if (b) b.anchor = key;
        return bars;
    }

    // 과제 이름 옆 칩: 진행률(사용자 요청). 색은 서버 판정 — 지연 빨강, 지연 위험 노랑, 완료 초록, 그 밖 강조색
    function progressChip(m) {
        var cls = m.delayDays > 0 ? 'alarm' : m.atRisk ? 'warn' : m.state === 'done' ? 'ok' : m.state === 'active' ? 'accent' : '';
        var tip = m.delayDays > 0 ? '지연 D+' + m.delayDays : m.atRisk ? '지연 위험' + (m.riskDays > 0 ? ' 예상 +' + m.riskDays + '일' : '') : m.stateLabel;
        return '<span class="chip ' + cls + '" title="진행률 ' + m.progress + '% · ' + App.esc(tip) + '">' + m.progress + '%</span>';
    }

    function rows() {
        var out = [];
        (data.members || []).forEach(function (m) {
            var href = App.url('/Projects/Detail?id=' + m.id);
            var lanes = packLanes(m.stages);
            var count = lanes.reduce(function (a, k) { return Math.max(a, k + 1); }, 1);
            var bars = [];
            m.stages.forEach(function (s, i) {
                bars = bars.concat(anchor(Gantt.stageBars(s, i, laneAt(lanes[i], count), true), 's' + s.id));
            });
            var key = 'p' + m.id;
            var expanded = !!open[key];
            out.push({
                key: key, cls: 'project', title: m.title,
                sub: m.corporation + (m.currentStage && m.state === 'active' ? ' · ' + m.currentStage : ' · ' + m.stateLabel),
                side: progressChip(m), href: href, height: count > 1 ? 8 + count * LANE_H : 50, bars: bars,
                toggle: m.stages.length ? { expanded: expanded } : null
            });
            if (!expanded) return;
            m.stages.forEach(function (s, i) {
                var side = s.status === 'late' ? '<span class="alarm">D+' + s.lateDays + '</span>'
                    : s.completedDate ? '<span class="ok">완료</span>' : '';
                out.push({
                    key: 's' + s.id, cls: 'stage', title: s.name, side: side, href: href, height: 36,
                    bars: anchor(Gantt.stageBars(s, i, stageLane, false), 's' + s.id)
                });
            });
        });
        return out;
    }

    function links() {
        return (data.links || []).map(function (l) {
            return { from: 's' + l.fromStage, to: 's' + l.toStage, cls: l.violated ? 'bad' : '' };
        });
    }

    function goals() {
        var t = data.group && data.group.targetDate;
        return t ? [{ date: t, label: '완료 목표 ' + D.md(t) }] : [];
    }

    function render(keepScroll) {
        if (!host) return;
        gantt = Gantt.render(host, {
            rows: rows(), links: links(), goals: goals(), today: data.today, holidays: data.holidays, zoom: zoom,
            corner: '과제', keepScroll: keepScroll,
            onToggle: function (r) {
                if (open[r.key]) delete open[r.key]; else open[r.key] = true;
                App.pref.set('group.open.' + gid, Object.keys(open).join(','));
                render(true);
                syncExpandAll();
            }
        });
        document.querySelectorAll('#zoom [data-zoom]').forEach(function (b) {
            b.classList.toggle('on', b.dataset.zoom === zoom);
            b.setAttribute('aria-pressed', b.dataset.zoom === zoom ? 'true' : 'false');
        });
    }

    var expandAll = document.getElementById('expand-all');
    function allOpen() {
        return (data.members || []).every(function (m) { return !m.stages.length || open['p' + m.id]; });
    }
    function syncExpandAll() {
        if (expandAll) expandAll.textContent = allOpen() ? '모두 접기' : '모두 펼치기';
    }
    if (expandAll) {
        expandAll.addEventListener('click', function () {
            var close = allOpen();
            open = {};
            if (!close) (data.members || []).forEach(function (m) { open['p' + m.id] = true; });
            App.pref.set('group.open.' + gid, Object.keys(open).join(','));
            render(true);
            syncExpandAll();
        });
    }

    document.querySelectorAll('#zoom [data-zoom]').forEach(function (b) {
        b.addEventListener('click', function () {
            zoom = b.dataset.zoom;
            App.pref.set('group.zoom', zoom);
            render(false);
        });
    });

    var todayBtn = document.getElementById('go-today');
    if (todayBtn) todayBtn.addEventListener('click', function () { if (gantt) gantt.scrollToToday(); });

    // 과제 넣기·빼기 창: 후보 검색(글자 포함)과 바뀌는 수 요약
    var dlg = document.getElementById('members-dlg');
    if (dlg) {
        var search = document.getElementById('member-search');
        var none = document.getElementById('member-none');
        var summary = document.getElementById('member-summary');
        var filter = function () {
            var q = (search.value || '').trim().toLowerCase();
            var shown = 0;
            dlg.querySelectorAll('#member-candidates [data-search]').forEach(function (row) {
                var hit = !q || row.dataset.search.toLowerCase().indexOf(q) >= 0 || row.querySelector('input').checked;
                row.hidden = !hit;
                if (hit) shown++;
            });
            none.hidden = shown > 0 || !q;
        };
        var sum = function () {
            var out = dlg.querySelectorAll('[data-member-keep]:not(:checked)').length;
            var add = dlg.querySelectorAll('input[name=Add]:checked').length;
            summary.textContent = add || out ? [add ? '넣기 ' + add : '', out ? '빼기 ' + out : ''].filter(Boolean).join(' · ') : '';
        };
        if (search) {
            search.addEventListener('input', filter);
            search.addEventListener('keydown', function (e) { if (e.key === 'Enter') e.preventDefault(); });
        }
        dlg.addEventListener('change', sum);
    }

    // 되돌리기 어려운 동작(프로젝트 삭제)은 화면 확인 창을 거친다
    document.querySelectorAll('[data-confirm]').forEach(function (btn) {
        btn.addEventListener('click', async function (e) {
            if (btn.dataset.confirmed) return;
            e.preventDefault();
            var ok = await App.confirm({ title: '프로젝트 삭제', message: btn.dataset.confirm, verb: '삭제' });
            if (!ok) return;
            btn.dataset.confirmed = '1';
            btn.click();
        });
    });

    // 정보 수정 단추: 접힌 수정 칸을 펼치고 그리로 간다
    var editOpen = document.getElementById('group-edit-open');
    var editBox = document.getElementById('group-edit');
    if (editOpen && editBox) editOpen.addEventListener('click', function () { editBox.open = true; });

    render(false);
    syncExpandAll();

    var lastW = window.innerWidth;
    window.addEventListener('resize', function () {
        if (window.innerWidth === lastW) return;
        lastW = window.innerWidth;
        render(true);
    });
})();
