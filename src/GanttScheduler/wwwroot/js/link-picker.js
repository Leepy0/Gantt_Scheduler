// 선행 작업 선택기 — 표 편집의 선행 칸과 작업 팝업이 함께 쓴다(사용자 요청 '선행 작업을 더 쉽게' B안).
// 칸은 고른 선행을 칩으로 보이는 단추 하나, 누르면 검색·여러 개 고르기·유형·간격을 한 곳에서 정하는 창이 뜬다.
// 날짜 칸 달력(datepicker.js)과 같이 popover 로 띄워 시트(dialog)의 overflow 에 잘리지 않고, 시트의 입력(form)에는 섞이지 않게 form 밖에 붙인다.
// 연결 하나: { id, type: 'fs'|'ss'|'ff', lag }. id 는 부르는 쪽의 줄 이름(작업 Id 또는 표의 Key)이다
window.LinkPicker = (function () {
    'use strict';

    var esc = App.esc, icon = App.icon;
    var TYPES = [['fs', '끝나면 시작'], ['ss', '같이 시작'], ['ff', '같이 끝']];
    var MAX_LAG = 250;      // Rules.MaxLagDays
    var st = null, pop = null;

    function typeName(type) { return (TYPES.filter(function (t) { return t[0] === type; })[0] || TYPES[0])[1]; }
    // 기본(끝나면 시작·간격 0)이 아닐 때만 덧붙인다
    function extra(l) { return (l.type && l.type !== 'fs' ? ' · ' + typeName(l.type) : '') + (l.lag > 0 ? ' +' + l.lag + '일' : ''); }
    function typeOptions(type) {
        return TYPES.map(function (t) { return '<option value="' + t[0] + '"' + (t[0] === (type || 'fs') ? ' selected' : '') + '>' + t[1] + '</option>'; }).join('');
    }
    function lagOf(value) { return Math.max(0, Math.min(MAX_LAG, parseInt(value, 10) || 0)); }

    // 칸 안쪽. one: 첫 선행만 보이고 나머지는 '+n'(표 — 줄 높이를 지킨다)
    function chips(links, titleOf, one) {
        if (!links.length) return '<span class="lp-none">없음</span>';
        var shown = one ? links.slice(0, 1) : links;
        return shown.map(function (l) { return '<span class="lp-chip"><span>' + esc(titleOf(l.id) + extra(l)) + '</span></span>'; }).join('') +
            (links.length > shown.length ? '<span class="lp-more">+' + (links.length - shown.length) + '</span>' : '');
    }
    function text(links, titleOf) {
        return links.map(function (l) { return titleOf(l.id) + ' (' + typeName(l.type) + (l.lag > 0 ? ' +' + l.lag + '근무일' : '') + ')'; }).join(', ');
    }

    // opts: { items: [{ id, title, group, dates }], links, group: 먼저 보일 묶음(지금 단계), onChange(links) }
    function open(anchor, opts) {
        if (st && st.anchor === anchor) { close(true); return; }
        close();
        st = { anchor: anchor, items: opts.items, group: opts.group, links: opts.links.map(function (l) { return { id: l.id, type: l.type || 'fs', lag: l.lag || 0 }; }), onChange: opts.onChange, q: '', at: -1 };
        pop = document.createElement('div');
        pop.className = 'lp';
        pop.setAttribute('role', 'dialog');
        pop.setAttribute('aria-label', '선행 작업 선택');
        pop.innerHTML = '<input type="search" class="lp-q" placeholder="작업명 검색 · Enter 선택" aria-label="작업명 검색" autocomplete="off" />' +
            '<div class="lp-picked" data-lp-picked></div><div class="lp-list" data-lp-list></div>';
        var native = typeof pop.showPopover === 'function';
        if (native) pop.setAttribute('popover', 'manual');
        (anchor.closest('dialog[open]') || document.body).appendChild(pop);
        if (native) pop.showPopover();
        anchor.setAttribute('aria-expanded', 'true');
        bind();
        renderPicked();
        renderList();
        place();
        pop.querySelector('.lp-q').focus();
    }

    function close(refocus) {
        if (!pop) return;
        var a = st.anchor;
        a.removeAttribute('aria-expanded');
        try { if (pop.matches(':popover-open')) pop.hidePopover(); } catch (e) { /* 이미 닫힘 */ }
        pop.remove();
        pop = null; st = null;
        if (refocus && a.isConnected) a.focus();
    }

    function place() {
        var r = st.anchor.getBoundingClientRect(), vw = document.documentElement.clientWidth, vh = window.innerHeight;
        var h = pop.offsetHeight, top = r.bottom + 4;
        if (top + h > vh - 8 && r.top - 4 - h >= 8) top = r.top - 4 - h;
        pop.style.top = Math.max(8, Math.min(top, vh - h - 8)) + 'px';
        pop.style.left = Math.max(8, Math.min(r.left, vw - pop.offsetWidth - 8)) + 'px';
    }

    function item(id) { return st.items.filter(function (x) { return String(x.id) === String(id); })[0]; }
    function linkOf(id) { return st.links.filter(function (l) { return String(l.id) === String(id); })[0]; }

    function renderPicked() {
        var box = pop.querySelector('[data-lp-picked]');
        box.innerHTML = st.links.map(function (l) {
            var x = item(l.id);
            var name = x ? x.title : '';
            return '<div class="lp-row on" data-lp-link="' + esc(l.id) + '"><span class="lp-title" title="' + esc(name) + '">' + esc(name) + '</span>' +
                '<select data-lp-type aria-label="' + esc(name) + ' 유형">' + typeOptions(l.type) + '</select>' +
                '<input type="number" data-lp-lag min="0" max="' + MAX_LAG + '" step="1" value="' + l.lag + '" aria-label="' + esc(name) + ' 간격(근무일)" title="간격(근무일)" /><span class="lp-unit">일</span>' +
                '<button type="button" class="btn icon small ghost" data-lp-remove aria-label="' + esc(name) + ' 선행 해제" title="선행 해제">' + icon('x') + '</button></div>';
        }).join('');
        box.hidden = !st.links.length;
    }

    function renderList() {
        var q = st.q.trim().toLowerCase(), groups = [], by = {};
        st.items.forEach(function (x) {
            if (linkOf(x.id) || (q && (x.title + ' ' + x.group).toLowerCase().indexOf(q) < 0)) return;
            if (!by[x.group]) { by[x.group] = []; groups.push(x.group); }
            by[x.group].push(x);
        });
        // 같은 단계의 작업을 먼저
        if (by[st.group]) groups = [st.group].concat(groups.filter(function (g) { return g !== st.group; }));
        pop.querySelector('[data-lp-list]').innerHTML = groups.map(function (g) {
            return '<div class="lp-group">' + esc(g) + '</div>' + by[g].map(function (x) {
                return '<button type="button" class="lp-row" data-lp-add="' + esc(x.id) + '" tabindex="-1"><span class="lp-title">' + esc(x.title) + '</span><span class="lp-dates">' + esc(x.dates || '') + '</span></button>';
            }).join('');
        }).join('') || '<div class="lp-empty">' + (q ? '검색 결과 없음' : st.items.length ? '더 고를 작업 없음' : '작업 없음') + '</div>';
        mark(q ? 0 : -1);
    }
    function mark(i) {
        var list = pop.querySelectorAll('[data-lp-add]');
        st.at = Math.max(-1, Math.min(i, list.length - 1));
        list.forEach(function (el, n) { el.classList.toggle('at', n === st.at); });
        if (st.at >= 0) list[st.at].scrollIntoView({ block: 'nearest' });
    }

    function emit() { st.onChange(st.links.map(function (l) { return { id: l.id, type: l.type, lag: l.lag }; })); }
    function add(id) {
        st.links.push({ id: item(id).id, type: 'fs', lag: 0 });
        var box = pop.querySelector('.lp-q');
        box.value = ''; st.q = '';
        renderPicked(); renderList(); place();
        box.focus();
        emit();
    }

    function bind() {
        pop.addEventListener('input', function (e) {
            // 창이 시트 안에 붙어 있어도 시트의 입력으로 세지 않게
            e.stopPropagation();
            if (e.target.matches('.lp-q')) { st.q = e.target.value; renderList(); return; }
            if (e.target.matches('[data-lp-lag]')) { linkOf(e.target.closest('[data-lp-link]').dataset.lpLink).lag = lagOf(e.target.value); emit(); }
        });
        pop.addEventListener('change', function (e) {
            e.stopPropagation();
            if (e.target.matches('[data-lp-type]')) { linkOf(e.target.closest('[data-lp-link]').dataset.lpLink).type = e.target.value; emit(); }
        });
        pop.addEventListener('click', function (e) {
            var a = e.target.closest('[data-lp-add]');
            if (a) { add(a.dataset.lpAdd); return; }
            var r = e.target.closest('[data-lp-remove]');
            if (!r) return;
            var id = r.closest('[data-lp-link]').dataset.lpLink;
            st.links = st.links.filter(function (l) { return String(l.id) !== id; });
            renderPicked(); renderList(); place();
            pop.querySelector('.lp-q').focus();
            emit();
        });
        pop.addEventListener('keydown', function (e) {
            if (e.isComposing) return;
            // Esc 는 이 창만 닫는다(시트까지 닫지 않게)
            if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(true); return; }
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                if (!e.target.matches('.lp-q')) return;
                e.preventDefault();
                mark(st.at + (e.key === 'ArrowDown' ? 1 : -1));
            } else if (e.key === 'Enter') {
                if (e.target.closest('button')) return;
                e.preventDefault();
                var hit = e.target.matches('.lp-q') ? pop.querySelectorAll('[data-lp-add]')[st.at] : null;
                if (hit) add(hit.dataset.lpAdd); else close(true);
            }
        });
    }

    document.addEventListener('pointerdown', function (e) {
        if (pop && !pop.contains(e.target) && !st.anchor.contains(e.target)) close();
    }, true);
    document.addEventListener('focusin', function (e) {
        if (pop && !pop.contains(e.target) && !st.anchor.contains(e.target)) close();
    });
    window.addEventListener('resize', function () { if (pop) place(); });
    document.addEventListener('scroll', function (e) {
        if (!pop || pop.contains(e.target)) return;
        if (st.anchor.isConnected) place(); else close();
    }, true);

    return { open: open, close: close, chips: chips, text: text, typeOptions: typeOptions, typeName: typeName, lagOf: lagOf, MAX_LAG: MAX_LAG,
        isOpen: function (anchor) { return !!st && (!anchor || st.anchor === anchor); } };
})();
