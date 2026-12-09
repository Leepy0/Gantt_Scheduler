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

    applyOpen();
    applyUnit();
    applyFold();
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
