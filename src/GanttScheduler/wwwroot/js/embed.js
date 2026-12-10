// 임베드 화면(/Embed/Gantt·/Embed/Schedule): 다른 사이트의 iframe 안에서 혼자 도는 작은 스크립트.
// 계산은 하지 않는다 — 30초마다 데이터 버전(?handler=Stamp)만 묻고, 바뀌었을 때만 같은 주소를 다시 받아 #embed 를 바꾼다(상황판과 같은 방식).
// app.js 를 싣지 않는 것은 사용자 이름·알림 확인처럼 등록된 사용자를 전제로 한 요청을 iframe 에서 보내지 않기 위해서다
(function () {
    'use strict';
    var POLL_MS = 30 * 1000;
    var busy = false;

    function root() { return document.getElementById('embed'); }

    // 간트를 처음 열면 오늘이 왼쪽 3분의 1쯤 오게 — 긴 과제는 앞부분만 보이면 '지금'을 찾기 어렵다
    function scrollToToday() {
        var g = document.querySelector('[data-embed-gantt]');
        var box = document.querySelector('[data-eg-scroll]');
        if (!g || !box) return;
        var i = parseInt(g.getAttribute('data-today'), 10);
        if (isNaN(i) || i < 0) return;
        var day = box.scrollWidth / parseInt(getComputedStyle(g).getPropertyValue('--eg-n'), 10);
        var x = i * day - box.clientWidth / 3;
        if (x > 0) box.scrollLeft = x;
    }

    // 이번 주 변경 접기·펴기: 보는 사람이 펼쳐 두면 30초마다 화면을 바꿔도, 다음에 열어도 펼친 채로 둔다.
    // 넣은 사이트 안(제3자 iframe)에서는 저장소가 막히거나 나뉠 수 있어 실패하면 기본(접힘)으로 둔다
    var OPEN_KEY = 'embed-changes-open';
    function savedOpen() { try { return localStorage.getItem(OPEN_KEY) === '1'; } catch (e) { return false; } }
    function saveOpen(open) { try { localStorage.setItem(OPEN_KEY, open ? '1' : '0'); } catch (e) { /* 기억 못 해도 접고 펴기는 된다 */ } }
    var openNow = savedOpen();
    function applyOpen() {
        var c = document.querySelector('[data-eg-changes]');
        if (c) c.open = openNow;
    }

    // 간트 칸 단위(일·주): 보는 사람이 고른 값을 화면 종류별로 기억한다(없으면 주소 ?unit= 또는 화면 기본 — data-default).
    // 막대 위치는 서버가 준 날짜 칸 번호 그대로이고 하루 칸 너비만 CSS(eg-week)로 바뀐다
    var UNIT_KEY = 'embed-unit-' + location.pathname.split('/').pop().toLowerCase();
    function savedUnit() { try { return localStorage.getItem(UNIT_KEY); } catch (e) { return null; } }
    var unitNow = savedUnit();
    function applyUnit() {
        var box = document.querySelector('[data-eg-unit]');
        var g = document.querySelector('[data-embed-gantt]');
        var unit = unitNow || (box && box.getAttribute('data-default')) || 'day';
        if (g) g.classList.toggle('eg-week', unit === 'week');
        if (box) box.querySelectorAll('[data-unit]').forEach(function (b) { b.setAttribute('aria-pressed', String(b.getAttribute('data-unit') === unit)); });
    }

    // 프로젝트 임베드의 과제별 접기: 접은 과제(번호)를 프로젝트마다 기억한다. 30초마다 바뀌는 화면에도 다시 건다
    function foldKey() { var g = document.querySelector('[data-fold-key]'); return g ? 'embed-fold-' + g.getAttribute('data-fold-key') : null; }
    function savedFold() {
        var k = foldKey();
        try { return k ? (localStorage.getItem(k) || '').split(',').filter(Boolean) : []; } catch (e) { return []; }
    }
    var folded = savedFold();
    function saveFold() { var k = foldKey(); try { if (k) localStorage.setItem(k, folded.join(',')); } catch (e) { /* 기억 못 해도 접기는 된다 */ } }
    function applyFold() {
        var g = document.querySelector('[data-fold-key]');
        if (!g) return;
        var all = [];
        g.querySelectorAll('[data-eg-fold]').forEach(function (b) {
            var id = b.getAttribute('data-eg-fold');
            all.push(id);
            var closed = folded.indexOf(id) >= 0;
            b.setAttribute('aria-expanded', String(!closed));
            b.closest('.eg-name').classList.toggle('folded', closed);
        });
        g.querySelectorAll('[data-eg-of]').forEach(function (el) { el.hidden = folded.indexOf(el.getAttribute('data-eg-of')) >= 0; });
        var allBtn = document.querySelector('[data-eg-fold-all]');
        if (allBtn) allBtn.textContent = all.length && all.every(function (id) { return folded.indexOf(id) >= 0; }) ? '모두 펼치기' : '모두 접기';
    }

    // 과제 임베드 보기: 기본(이전·진행·다음 단계만)·상세(모든 단계) — 사용자 요청으로 이름을 간략히·자세히에서 바꿈. 고른 보기는 이 브라우저에 기억
    var MODE_KEY = 'embed-mode-gantt';
    function savedMode() { try { return localStorage.getItem(MODE_KEY); } catch (e) { return null; } }
    var modeNow = savedMode();
    // 단계별 작업 접기: 기본은 모두 접힘 — 펼친 단계(번호)만 과제마다 기억한다
    function sopenKey() { var g = document.querySelector('[data-sfold-key]'); return g ? 'embed-sopen-' + g.getAttribute('data-sfold-key') : null; }
    function savedSopen() {
        var k = sopenKey();
        try { return k ? (localStorage.getItem(k) || '').split(',').filter(Boolean) : []; } catch (e) { return []; }
    }
    var sopen = savedSopen();
    function saveSopen() { var k = sopenKey(); try { if (k) localStorage.setItem(k, sopen.join(',')); } catch (e) { /* 기억 못 해도 접기는 된다 */ } }
    function applyStages() {
        var g = document.querySelector('[data-sfold-key]');
        if (!g) return;
        var box = document.querySelector('[data-eg-mode]');
        var mode = modeNow || (box && box.getAttribute('data-default')) || 'brief';
        if (box) box.querySelectorAll('[data-mode]').forEach(function (b) { b.setAttribute('aria-pressed', String(b.getAttribute('data-mode') === mode)); });
        var shown = {};
        g.querySelectorAll('.eg-names [data-eg-st]').forEach(function (n) {
            shown[n.getAttribute('data-eg-st')] = mode === 'full' || n.getAttribute('data-eg-role') !== '';
        });
        var visibleIds = [];
        // 서버가 빈 값으로 둔 속성(작업 줄의 data-eg-st, 단계 줄의 data-eg-sw)은 건너뛴다
        g.querySelectorAll('[data-eg-st]:not([data-eg-st=""])').forEach(function (el) {
            var id = el.getAttribute('data-eg-st');
            var closed = sopen.indexOf(id) < 0;
            el.hidden = !shown[id];
            el.classList.toggle('folded', closed);
            var b = el.querySelector('[data-eg-sfold]');
            if (b) { b.setAttribute('aria-expanded', String(!closed)); if (shown[id] && visibleIds.indexOf(id) < 0) visibleIds.push(id); }
        });
        g.querySelectorAll('[data-eg-sw]:not([data-eg-sw=""])').forEach(function (el) {
            var id = el.getAttribute('data-eg-sw');
            el.hidden = !shown[id] || sopen.indexOf(id) < 0;
        });
        var allBtn = document.querySelector('[data-eg-sfold-all]');
        if (allBtn) {
            allBtn.hidden = visibleIds.length === 0;
            allBtn.textContent = visibleIds.some(function (id) { return sopen.indexOf(id) >= 0; }) ? '모두 접기' : '모두 펼치기';
        }
    }

    document.addEventListener('click', function (e) {
        var m = e.target.closest('[data-mode]');
        if (m) {
            modeNow = m.getAttribute('data-mode');
            try { localStorage.setItem(MODE_KEY, modeNow); } catch (err) { /* 기억 못 해도 바뀐다 */ }
            applyStages();
            postHeight();
            return;
        }
        var sf = e.target.closest('[data-eg-sfold]');
        if (sf) {
            var sid = sf.getAttribute('data-eg-sfold');
            var at2 = sopen.indexOf(sid);
            if (at2 >= 0) sopen.splice(at2, 1); else sopen.push(sid);
            saveSopen();
            applyStages();
            postHeight();
            return;
        }
        if (e.target.closest('[data-eg-sfold-all]')) {
            var vis = Array.prototype.filter.call(document.querySelectorAll('.eg-names [data-eg-sfold]'), function (b) { return !b.closest('[data-eg-st]').hidden; })
                .map(function (b) { return b.getAttribute('data-eg-sfold'); });
            var anyOpen = vis.some(function (x) { return sopen.indexOf(x) >= 0; });
            sopen = anyOpen ? [] : vis;
            saveSopen();
            applyStages();
            postHeight();
        }
    });

    document.addEventListener('click', function (e) {
        var u = e.target.closest('[data-unit]');
        if (u) {
            unitNow = u.getAttribute('data-unit');
            try { localStorage.setItem(UNIT_KEY, unitNow); } catch (err) { /* 기억 못 해도 바뀐다 */ }
            applyUnit();
            scrollToToday();
            return;
        }
        var f = e.target.closest('[data-eg-fold]');
        if (f) {
            var id = f.getAttribute('data-eg-fold');
            var at = folded.indexOf(id);
            if (at >= 0) folded.splice(at, 1); else folded.push(id);
            saveFold();
            applyFold();
            postHeight();
            return;
        }
        if (e.target.closest('[data-eg-fold-all]')) {
            var ids = Array.prototype.map.call(document.querySelectorAll('[data-eg-fold]'), function (b) { return b.getAttribute('data-eg-fold'); });
            var allClosed = ids.every(function (x) { return folded.indexOf(x) >= 0; });
            folded = allClosed ? [] : ids;
            saveFold();
            applyFold();
            postHeight();
        }
    });

    function replace(html) {
        var doc = new DOMParser().parseFromString(html, 'text/html');
        var next = doc.getElementById('embed');
        var cur = root();
        if (!next || !cur) return;
        // 보던 가로 위치를 지킨다(보는 중에 화면이 처음으로 튀지 않게)
        var box = cur.querySelector('[data-eg-scroll]');
        var left = box ? box.scrollLeft : null;
        cur.replaceWith(next);
        applyOpen();
        applyUnit();
        applyFold();
        applyStages();
        var nbox = next.querySelector('[data-eg-scroll]');
        if (nbox && left != null) nbox.scrollLeft = left; else scrollToToday();
        postHeight();
    }

    function check() {
        var el = root();
        if (busy || !el || document.hidden) return;
        var url = el.getAttribute('data-stamp-url');
        if (!url) return;
        busy = true;
        fetch(url, { headers: { 'Accept': 'application/json', 'X-Background': '1' }, cache: 'no-store' })
            .then(function (r) { return r.ok ? r.json() : null; })
            .then(function (j) {
                if (!j) return null;
                if (j.build && j.build !== document.documentElement.getAttribute('data-build')) { location.reload(); return null; }
                postHeight(true);   // 늦게 붙은 넣은 쪽 스크립트도 30초 안에는 높이를 받는다
                if (j.stamp === root().getAttribute('data-stamp')) return null;
                return fetch(location.href, { headers: { 'X-Background': '1' }, cache: 'no-store' }).then(function (r) { return r.ok ? r.text() : null; });
            })
            .then(function (html) { if (html) replace(html); })
            .catch(function () { /* 서버가 잠깐 안 보이면 마지막 화면을 그대로 둔다 */ })
            .then(function () { busy = false; });
    }

    // 넣은 사이트가 iframe 높이를 내용에 맞출 수 있게 높이를 알린다(받지 않으면 아무 일도 없다).
    // 값은 높이 숫자뿐이라 어느 출처에 보내도 새는 정보가 없다 — 넣는 사이트 주소를 이 서버가 몰라도 되게 '*' 로 보낸다
    var lastHeight = 0;
    function postHeight(force) {
        if (window.parent === window) return;
        // 문서 전체 높이(scrollHeight)는 iframe 창 높이보다 작아지지 않아 접었을 때 줄어든 높이를 알릴 수 없다 — 내용(body) 높이를 잰다
        var h = Math.ceil(document.body.getBoundingClientRect().height);
        if (h === lastHeight && force !== true) return;
        lastHeight = h;
        window.parent.postMessage({ type: 'gantt-scheduler-embed', height: h, path: location.pathname }, '*');
    }

    // 반영 시각: "방금·n분 전·n시간 전·n일 전"(사용자 요청). 새 내용으로 바뀌면(replace) 새 요소라 다시 0부터 센다
    function tickAsOf() {
        var el = document.querySelector('[data-asof]');
        if (!el) return;
        if (!el.getAttribute('data-loaded')) el.setAttribute('data-loaded', String(Date.now()));
        var min = Math.floor((Date.now() - Number(el.getAttribute('data-loaded'))) / 60000);
        el.textContent = '반영 ' + (min < 1 ? '방금' : min < 60 ? min + '분 전' : min < 1440 ? Math.floor(min / 60) + '시간 전' : Math.floor(min / 1440) + '일 전');
    }

    applyOpen();
    tickAsOf();
    setInterval(tickAsOf, 30000);
    applyUnit();
    applyFold();
    applyStages();
    scrollToToday();
    postHeight();
    // toggle 은 버블링되지 않아 붙잡기 단계에서 받는다(30초마다 바뀌는 #embed 에도 그대로 듣는다)
    document.addEventListener('toggle', function (e) {
        if (!e.target.matches || !e.target.matches('[data-eg-changes]')) return;
        if (e.target.open !== openNow) { openNow = e.target.open; saveOpen(openNow); }
        postHeight();
    }, true);
    window.addEventListener('resize', postHeight);
    // 글꼴·가로 스크롤 막대처럼 늦게 정해지는 높이도 따라가게 내용 크기를 지켜본다
    if (window.ResizeObserver) new ResizeObserver(function () { postHeight(); }).observe(document.body);
    // 넣은 쪽 스크립트가 iframe 보다 늦게 읽혀 첫 알림을 놓쳤을 수 있다 — 잠시 뒤 같은 높이를 한 번 더 알린다
    setTimeout(function () { postHeight(true); }, 1500);
    setInterval(check, POLL_MS);
    // 다른 탭에 있다 돌아오면 바로 한 번 확인
    document.addEventListener('visibilitychange', function () { if (!document.hidden) check(); });
})();
