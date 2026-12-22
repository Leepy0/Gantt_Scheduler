/* 날짜 칸 달력 — 브라우저 기본 달력 대신 앱 달력을 띄운다.
   브라우저 달력은 브라우저마다 모양이 다르고 주차·주말·공휴일을 보여 주지 못한다.

   - 칸은 input[type=date] 그대로 둔다: 폼 값(yyyy-MM-dd), 칸에 직접 입력, app.js 의 복사·붙여넣기, 화면마다 붙은 input·change 처리가
     하나도 바뀌지 않게 하려고. 브라우저 달력 단추만 CSS 로 숨기고(html.dp-on), 칸을 누르거나 Alt+↓ 에서 이 달력을 연다.
   - 터치 기기와 Firefox 는 그대로 둔다: 휴대폰은 기본 날짜 선택이 손가락에 맞고, Firefox 는 칸을 누르면 자기 달력을 막을 수 없이 연다.
   - 한 칸: 한 달 달력(A안). 주차 열(W50 — 간트 날짜 줄과 같은 ISO 주차), 주말·공휴일 회색 바탕, 공휴일 점·이름, 오늘 테두리.
     제목을 누르면 월 고르기.
   - 짝 칸: data-range-start="k" 와 data-range-end="k"(같은 행·폼 안)는 두 달 기간 달력(B안). 시작 → 종료를 연달아 고르고 '적용'.
     요약 줄의 근무일 수와 '+1주·+2주·+1달·월말' 의 근무일 맞춤은 서버(/api/workdays — WorkCalendar)가 센다. JS 는 달력 칸만 그린다.
   - 공휴일은 /api/holidays 를 연도별로 한 번 읽는다(못 읽으면 주말만 회색).
   - 대화상자(showModal) 안에서는 달력을 그 대화상자 안에 붙인다 — 바깥은 비활성(inert)이라 눌리지 않는다.
     popover 로 띄워 맨 위 층에 그리므로 시트의 overflow·transform 에 잘리지 않는다. */
(function () {
    'use strict';
    if (!window.App) return;
    var fine = window.matchMedia && window.matchMedia('(pointer: fine)').matches;
    if (!fine || /Firefox\//.test(navigator.userAgent)) return;
    document.documentElement.classList.add('dp-on');

    var DAY = 86400000;
    var WD = ['일', '월', '화', '수', '목', '금', '토'];
    var esc = App.esc;
    var pop = null;            // 지금 열린 달력 요소
    var st = null;             // 열린 달력의 상태
    var holidays = {};         // 'yyyy-MM-dd' → 이름
    var loadedYears = {};      // 연도 → true(받음) | Promise(받는 중)

    function z(v) { return (v < 10 ? '0' : '') + v; }
    function num(s) { var p = s.split('-'); return Math.round(Date.UTC(+p[0], +p[1] - 1, +p[2]) / DAY); }
    function str(n) { return new Date(n * DAY).toISOString().slice(0, 10); }
    function valid(s) { return /^\d{4}-\d{2}-\d{2}$/.test(s || ''); }
    function dow(s) { return new Date(num(s) * DAY).getUTCDay(); }
    function md(s) { return s.slice(5) + ' (' + WD[dow(s)] + ')'; }
    // ISO 주차: 그 주 목요일이 든 해의 몇째 주 (서버 ISOWeek 와 같은 셈)
    function isoWeek(s) {
        var n = num(s), thu = n - ((dow(s) + 6) % 7) + 3;
        var y = new Date(thu * DAY).getUTCFullYear();
        return Math.floor((thu - Math.round(Date.UTC(y, 0, 1) / DAY)) / 7) + 1;
    }
    function wk(s) { return 'W' + z(isoWeek(s)); }
    // 월 번호(연*12+월0) ↔ 'yyyy-MM-01'
    function monthOf(s) { return +s.slice(0, 4) * 12 + (+s.slice(5, 7) - 1); }
    function firstOf(m) { return Math.floor(m / 12) + '-' + z(m % 12 + 1) + '-01'; }
    function lastOf(m) { return str(num(firstOf(m + 1)) - 1); }
    function today() { return App.today || App.localToday(); }

    function loadHolidays(y) {
        if (loadedYears[y]) return loadedYears[y] === true ? Promise.resolve() : loadedYears[y];
        loadedYears[y] = App.get(App.url('/api/holidays?year=' + y)).then(function (r) {
            (r.holidays || []).forEach(function (h) { holidays[h.date] = h.name; });
            loadedYears[y] = true;
        }, function () { loadedYears[y] = true; /* 못 읽으면 주말만 회색 — 다시 묻지 않는다 */ });
        return loadedYears[y];
    }
    function ensureHolidays(months) {
        var ys = {};
        months.forEach(function (m) { ys[Math.floor(m / 12)] = 1; });
        var waits = Object.keys(ys).filter(function (y) { return loadedYears[y] !== true; }).map(loadHolidays);
        if (waits.length) Promise.all(waits).then(function () { if (st) render(); });
    }

    // ── 짝 칸 찾기 ────────────────────────────────────────────────
    function scopeOf(el) { return el.closest('tr') || el.closest('form') || el.closest('dialog') || document; }
    function pairOf(el) {
        var k = el.getAttribute('data-range-start'), s, e;
        if (k != null) { s = el; e = scopeOf(el).querySelector('input[type=date][data-range-end="' + k + '"]'); }
        else if ((k = el.getAttribute('data-range-end')) != null) { e = el; s = scopeOf(el).querySelector('input[type=date][data-range-start="' + k + '"]'); }
        return s && e && !s.disabled && !e.disabled && !s.readOnly && !e.readOnly ? { start: s, end: e } : null;
    }

    // ── 열기·닫기 ────────────────────────────────────────────────
    function open(el, byKeyboard) {
        if (el.disabled || el.readOnly) return;
        if (st && st.el === el) return;
        close();
        var pair = pairOf(el);
        st = { el: el, pair: pair, mode: 'days', kb: !!byKeyboard };
        if (pair) {
            st.a = valid(pair.start.value) ? pair.start.value : '';
            st.b = valid(pair.end.value) ? pair.end.value : '';
            if (st.a && st.b && st.b < st.a) st.b = '';
            st.phase = el === pair.end && st.a ? 'end' : 'start';
            st.cursor = (el === pair.end ? st.b || st.a : st.a || st.b) || today();
            st.min = pair.start.min || ''; st.max = pair.end.max || '';
        } else {
            st.cursor = valid(el.value) ? el.value : today();
            st.min = el.min || ''; st.max = el.max || '';
        }
        st.view = monthOf(st.cursor);
        if (pair && el === pair.end && st.b && st.a && monthOf(st.a) < monthOf(st.b)) st.view = monthOf(st.b) - 1;

        pop = document.createElement('div');
        pop.className = 'dp' + (pair ? ' dp-range' : '');
        pop.setAttribute('role', 'dialog');
        pop.setAttribute('aria-label', pair ? '기간 선택' : '날짜 선택');
        var usePopover = typeof pop.showPopover === 'function';
        if (usePopover) pop.setAttribute('popover', 'manual');
        (el.closest('dialog[open]') || document.body).appendChild(pop);
        if (usePopover) pop.showPopover();
        render();
        place();
        el.setAttribute('aria-expanded', 'true');
        if (byKeyboard) focusCursor();
        if (pair) summary();
    }

    function close(refocus) {
        if (!pop) return;
        var el = st && st.el;
        if (el) el.removeAttribute('aria-expanded');
        if (pop.matches && pop.matches(':popover-open')) try { pop.hidePopover(); } catch (e) { /* 이미 닫힘 */ }
        pop.remove();
        pop = null; st = null;
        if (refocus && el) el.focus();
    }

    function place() {
        if (!pop || !st) return;
        var r = st.el.getBoundingClientRect();
        var w = pop.offsetWidth, h = pop.offsetHeight, vw = document.documentElement.clientWidth, vh = window.innerHeight;
        var top = r.bottom + 4;
        if (top + h > vh - 8 && r.top - 4 - h >= 8) top = r.top - 4 - h;
        var left = Math.min(r.left, vw - w - 8);
        pop.style.top = Math.max(8, top) + 'px';
        pop.style.left = Math.max(8, left) + 'px';
    }

    // ── 그리기 ────────────────────────────────────────────────────
    function icon(name) { return '<svg class="ic"><use href="#i-' + name + '" /></svg>'; }

    function render() {
        if (!pop || !st) return;
        var range = !!st.pair, html = '';
        if (st.mode === 'months') {
            var y = Math.floor(st.view / 12);
            html += '<div class="dp-head">' + navBtn('prev-year', 'left', '이전 해') + '<span class="dp-title">' + y + '년</span>' + navBtn('next-year', 'right', '다음 해') + '</div><div class="dp-months">';
            for (var m = 0; m < 12; m++) {
                var mm = y * 12 + m;
                html += '<button type="button" data-dp-month="' + mm + '"' + (mm === st.view ? ' class="on" aria-current="true"' : '') + '>' + (m + 1) + '월</button>';
            }
            html += '</div>';
        } else {
            var months = range ? [st.view, st.view + 1] : [st.view];
            ensureHolidays(months);
            html += '<div class="dp-head">' + navBtn('prev', 'left', '이전 달');
            months.forEach(function (m) {
                html += '<button type="button" class="dp-title" data-dp="months" title="월 고르기">' + Math.floor(m / 12) + '년 ' + (m % 12 + 1) + '월</button>';
            });
            html += navBtn('next', 'right', '다음 달') + '</div><div class="dp-cals">';
            months.forEach(function (m) { html += grid(m, range); });
            html += '</div>';
            if (range) html += '<div class="dp-sum" data-dp-sum>' + sumText(null) + '</div>';
        }
        html += foot(range);
        pop.innerHTML = html;
        if (st.kb) focusCursor();
    }

    function navBtn(act, ic, label) {
        return '<button type="button" class="dp-nav" data-dp="' + act + '" aria-label="' + label + '" title="' + label + '">' + icon(ic) + '</button>';
    }

    function grid(m, range) {
        var first = firstOf(m), n0 = num(first) - ((dow(first) + 6) % 7);   // 그 달 1일이 든 주의 월요일
        var t = today(), html = '<table class="dp-grid" role="grid"><thead><tr><th class="dp-wk" scope="col">주</th>';
        ['월', '화', '수', '목', '금', '토', '일'].forEach(function (d) { html += '<th scope="col">' + d + '</th>'; });
        html += '</tr></thead><tbody>';
        for (var r = 0; r < 6; r++) {
            var monday = str(n0 + r * 7);
            if (range && monthOf(monday) !== m && monthOf(str(n0 + r * 7 + 6)) !== m) continue;   // 두 달 달력은 그 달 날짜가 없는 줄을 그리지 않는다
            html += '<tr><td class="dp-wk">' + wk(monday) + '</td>';
            for (var c = 0; c < 7; c++) {
                var s = str(n0 + r * 7 + c), other = monthOf(s) !== m;
                if (other && range) { html += '<td></td>'; continue; }   // 두 달을 나란히 둘 때 이웃 달 날짜가 겹쳐 보이지 않게
                var cls = ['dp-day'], hol = holidays[s];
                if (other) cls.push('other');
                if (c >= 5 || hol) cls.push('off');
                if (hol) cls.push('hol');
                if (s === t) cls.push('today');
                if (range) {
                    if (s === st.a || s === st.b) cls.push('sel');
                    else if (st.a && st.b && s > st.a && s < st.b) cls.push('in');
                } else if (s === st.el.value) cls.push('sel');
                if (s === st.cursor) cls.push('cursor');
                var out = (st.min && s < st.min) || (st.max && s > st.max);
                var label = s + ' ' + WD[dow(s)] + '요일' + (hol ? ' ' + hol : '');
                html += '<td><button type="button" tabindex="-1" class="' + cls.join(' ') + '" data-dp-day="' + s + '"' +
                    (out ? ' disabled' : '') + ' aria-label="' + esc(label) + '"' + (hol ? ' title="' + esc(s.slice(5) + ' ' + hol) + '"' : '') + '>' +
                    (+s.slice(8)) + '</button></td>';
            }
            html += '</tr>';
        }
        return html + '</tbody></table>';
    }

    function foot(range) {
        if (range) {
            return '<div class="dp-foot">' +
                ['1w:+1주', '2w:+2주', '1m:+1달', 'eom:월말'].map(function (x) {
                    var p = x.split(':');
                    return '<button type="button" class="dp-chip" data-dp-quick="' + p[0] + '"' + (st.a ? '' : ' disabled') + ' title="시작일부터. 끝이 쉬는 날이면 직전 근무일">' + p[1] + '</button>';
                }).join('') +
                '<span class="dp-sp"></span>' +
                (st.pair.start.required || st.pair.end.required ? '' : '<button type="button" class="btn small" data-dp="clear">비우기</button>') +
                '<button type="button" class="btn small primary" data-dp="apply"' + (st.a && st.b ? '' : ' disabled') + '>적용</button></div>';
        }
        var v = st.el.value;
        return '<div class="dp-foot">' +
            '<button type="button" class="btn small" data-dp="today">오늘</button>' +
            (st.el.required ? '' : '<button type="button" class="btn small" data-dp="clear">비우기</button>') +
            '<span class="dp-sp"></span><span class="dp-info">' + (valid(v) ? esc(md(v) + ' · ' + wk(v)) : '') + '</span></div>';
    }

    // 기간 요약: 근무일 수는 서버 답(r)을 쓴다. 아직 없으면 달력일만
    function sumText(r) {
        if (!st.a) return '시작일 고르기';
        if (!st.b) return esc(md(st.a)) + ' ~ <b>종료일 고르기</b>';
        var days = num(st.b) - num(st.a) + 1;
        var head = esc(md(st.a)) + ' ~ ' + esc(md(st.b)) + ' · <b>' + days + '일</b>';
        if (!r) return head + ' · 근무일 …';
        var off = [];
        if (r.weekendDays) off.push('주말 ' + r.weekendDays);
        if (r.holidayDays) off.push('공휴일 ' + r.holidayDays);
        return head + ' · 근무일 <b>' + r.workDays + '일</b>' + (off.length ? ' (' + off.join('·') + ' 제외)' : '');
    }

    var sumSeq = 0;
    function summary() {
        if (!st || !st.pair) return;
        var box = pop.querySelector('[data-dp-sum]');
        if (box) box.innerHTML = sumText(null);
        if (!st.a || !st.b) return;
        var seq = ++sumSeq, a = st.a, b = st.b;
        App.get(App.url('/api/workdays?from=' + a + '&to=' + b)).then(function (r) {
            if (seq !== sumSeq || !st || st.a !== a || st.b !== b) return;
            var bx = pop && pop.querySelector('[data-dp-sum]');
            if (bx) bx.innerHTML = sumText(r);
        }, function () { /* 요약만 못 보임 — 고르기는 그대로 */ });
    }

    function focusCursor() {
        var b = pop && pop.querySelector('[data-dp-day="' + st.cursor + '"]:not([disabled])') || (pop && pop.querySelector('.dp-day:not([disabled]), [data-dp-month].on'));
        if (b) { b.tabIndex = 0; b.focus(); }
    }

    // ── 고르기 ────────────────────────────────────────────────────
    // range: 기간 달력이 시작·종료를 한꺼번에 넣는 중. 화면의 '시작을 옮기면 근무일을 지켜 종료도 옮긴다' 처리가
    // 사람이 고른 종료를 덮지 않게 이벤트에 표시한다(e.dpRange — detail·register·table-edit 이 본다)
    function setValue(el, v, range) {
        if (el.value === v) return;
        el.value = v;
        ['input', 'change'].forEach(function (type) {
            var ev = new Event(type, { bubbles: true });
            if (range) ev.dpRange = true;
            el.dispatchEvent(ev);
        });
    }

    function pick(s) {
        if (!st) return;
        if (!st.pair) { var el = st.el; close(true); setValue(el, s); return; }
        st.cursor = s;
        if (st.phase === 'start' || !st.a || s < st.a) {
            st.a = s;
            if (st.b && st.b < s) st.b = '';
            st.phase = 'end';
        } else {
            st.b = s;
        }
        render();
        summary();
    }

    function apply() {
        if (!st || !st.pair || !st.a || !st.b) return;
        var p = st.pair, a = st.a, b = st.b, back = st.el;
        close();
        // 시작을 먼저 넣는다 — 화면이 시작에 맞춰 종료를 옮겨도 사용자가 고른 종료가 마지막에 남는다
        setValue(p.start, a, true);
        setValue(p.end, b, true);
        back.focus();
    }

    function quick(kind) {
        if (!st || !st.a) return;
        var a = st.a, raw;
        if (kind === '1w') raw = str(num(a) + 6);
        else if (kind === '2w') raw = str(num(a) + 13);
        else if (kind === 'eom') raw = lastOf(monthOf(a));
        else {
            // 한 달 뒤 같은 날의 전날. 다음 달에 그날이 없으면(1-31 → 2월) 다음 달 마지막 날
            var nm = monthOf(a) + 1, d = +a.slice(8), last = +lastOf(nm).slice(8);
            raw = d > last ? lastOf(nm) : str(num(firstOf(nm)) + d - 2);
        }
        App.get(App.url('/api/workdays?from=' + a + '&to=' + raw)).then(function (r) {
            if (!st || st.a !== a) return;
            st.b = r.endWork || raw;
            st.cursor = st.b;
            st.phase = 'end';
            if (monthOf(st.b) > st.view + 1) st.view = monthOf(st.b) - 1;
            render();
            summary();
        }, function (e) { App.toast(e.message, 'error'); });
    }

    function moveCursor(days) {
        var n = str(num(st.cursor) + days);
        st.cursor = n;
        var span = st.pair ? 1 : 0, m = monthOf(n);
        if (m < st.view) st.view = m;
        else if (m > st.view + span) st.view = m - span;
        st.kb = true;
        render();
    }

    // ── 이벤트 ────────────────────────────────────────────────────
    function dateInput(t) { return t && t.matches && t.matches('input[type=date]') ? t : null; }

    // 칸을 누르면 연다(값 조각을 고치려고 누른 경우에도 — 글자 입력은 그대로 칸에 들어간다)
    document.addEventListener('click', function (e) {
        var el = dateInput(e.target);
        if (el) { open(el, false); return; }
    }, true);

    document.addEventListener('mousedown', function (e) {
        if (!pop) return;
        if (pop.contains(e.target)) { e.preventDefault(); return; }   // 칸의 포커스를 지킨다(달력 단추를 눌러도 칸에서 글자 입력이 이어지게)
        if (st && e.target === st.el) return;
        close();
    }, true);

    // 칸에서 글자로 고치면 달력도 따라간다
    document.addEventListener('input', function (e) {
        if (!st || e.target !== st.el || !valid(st.el.value)) return;
        if (st.pair) return;
        st.cursor = st.el.value; st.view = monthOf(st.cursor);
        render();
    }, true);

    document.addEventListener('focusin', function (e) {
        if (!pop || !st) return;
        if (pop.contains(e.target) || e.target === st.el) return;
        close();
    }, true);

    document.addEventListener('keydown', function (e) {
        var el = dateInput(e.target);
        if (el && !pop && ((e.altKey && e.key === 'ArrowDown') || e.key === 'F4')) {
            e.preventDefault();   // 브라우저 달력 대신
            open(el, true);
            return;
        }
        if (!pop || !st) return;
        var inPop = pop.contains(e.target);
        if (e.key === 'Escape') {
            e.preventDefault(); e.stopPropagation();   // 대화상자까지 닫히지 않게
            close(true);
            return;
        }
        if (el === st.el && e.altKey && e.key === 'ArrowDown') { e.preventDefault(); st.kb = true; focusCursor(); return; }
        if (!inPop || !e.target.hasAttribute('data-dp-day')) return;
        var step = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 }[e.key];
        if (step) { e.preventDefault(); moveCursor(step); return; }
        if (e.key === 'PageUp' || e.key === 'PageDown') {
            e.preventDefault();
            st.view += e.key === 'PageUp' ? -1 : 1;
            var c = monthOf(st.cursor), d = st.cursor.slice(8), mx = st.view;
            if (c < st.view || c > st.view + (st.pair ? 1 : 0)) st.cursor = firstOf(mx).slice(0, 8) + (+d > +lastOf(mx).slice(8) ? lastOf(mx).slice(8) : d);
            st.kb = true; render();
            return;
        }
        if (e.key === 'Enter' && st.pair && st.a && st.b && e.ctrlKey) { e.preventDefault(); apply(); }
    }, true);

    document.addEventListener('click', function (e) {
        if (!pop || !pop.contains(e.target)) return;
        var b = e.target.closest('button');
        if (!b || b.disabled) return;
        var day = b.getAttribute('data-dp-day');
        if (day) { pick(day); return; }
        var mon = b.getAttribute('data-dp-month');
        if (mon) { st.view = +mon; st.mode = 'days'; render(); place(); return; }
        var q = b.getAttribute('data-dp-quick');
        if (q) { quick(q); return; }
        switch (b.getAttribute('data-dp')) {
            case 'prev': st.view -= 1; break;
            case 'next': st.view += 1; break;
            case 'prev-year': st.view -= 12; break;
            case 'next-year': st.view += 12; break;
            case 'months': st.mode = 'months'; break;
            case 'today':
                var el = st.el, t = today();
                if ((st.min && t < st.min) || (st.max && t > st.max)) { App.toast('오늘은 고를 수 없는 날짜', 'error'); return; }
                close(true); setValue(el, t); return;
            case 'clear':
                if (st.pair) { var p = st.pair, back = st.el; close(); setValue(p.start, ''); setValue(p.end, ''); back.focus(); }
                else { var el2 = st.el; close(true); setValue(el2, ''); }
                return;
            case 'apply': apply(); return;
            default: return;
        }
        render(); place();
    });

    // 두 달 달력에서 종료를 고르는 동안 마우스가 가리키는 날까지 기간을 미리 칠한다
    document.addEventListener('mouseover', function (e) {
        if (!pop || !st || !st.pair || st.phase !== 'end' || !st.a || !pop.contains(e.target)) return;
        var h = e.target.closest && e.target.closest('[data-dp-day]');
        var to = h ? h.getAttribute('data-dp-day') : st.b;
        pop.querySelectorAll('[data-dp-day]').forEach(function (b) {
            var s = b.getAttribute('data-dp-day');
            b.classList.toggle('in', !!to && s > st.a && s < to);
            b.classList.toggle('sel', s === st.a || s === to);
        });
    });

    window.addEventListener('resize', function () { place(); });
    window.addEventListener('scroll', function (e) {
        if (!pop) return;
        if (pop.contains(e.target)) return;
        place();
    }, true);
})();
