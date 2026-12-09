// 과제 상세의 '임베드 주소' 단추: 주간 업무 사이트 등에 넣을 임베드 화면(프로젝트 일정 간트 / 전체 일정 표)을 고르고
// 주소와 iframe 태그를 복사한다. 고르는 칸은 샘플 그림 두 장을 가로로 놓고 그 아래 라디오로 고른다(사용자가 정한 모양 —
// 실제 화면을 띄우는 것보다 한눈에 비교된다). 주소는 서버 주소(location.origin)로 만든다 — 사용자가 지금 여는 주소가
// 다른 PC 에서도 열리는 주소이기 때문이다. 기본은 모든 사이트에 넣을 수 있고, 제한(Embed:FrameAncestors)은 관리자 몫이라 안내만 한다
(function () {
    'use strict';
    var btn = document.getElementById('embed-btn');
    if (!btn || !window.App) return;

    // 프로젝트(과제 묶음) 상세의 단추는 data-embed-group — 프로젝트 간트 하나만 고른다(주소는 ?group=, 과제 번호 ?project= 와 겹치지 않게)
    var group = btn.getAttribute('data-embed-group');
    var KINDS = group ? [
        { key: 'group', page: 'Group', param: 'group', id: group, label: '프로젝트 일정', note: '과제별 단계 간트 + 가동 목표 + 이번 주 변경', height: 600, img: '/img/embed-group.png' },
    ] : [
        { key: 'gantt', page: 'Gantt', param: 'project', label: '프로젝트 일정', note: '간트 + 이번 주 변경', height: 600, img: '/img/embed-gantt.png' },
        { key: 'schedule', page: 'Schedule', param: 'project', label: '전체 일정', note: '단계별 계획 일정·완료 일자 표', height: 180, img: '/img/embed-schedule.png' },
    ];

    function urlOf(kind) {
        return location.origin + App.url('/Embed/' + kind.page + '?' + kind.param + '=' + (kind.id || btn.getAttribute('data-embed-project')));
    }
    // 복사하는 태그: iframe + 높이 자동 맞춤 스크립트 한 덩어리.
    // - height 는 기본값으로 남긴다 — 스크립트를 지우는 에디터에서도 화면이 잘리지 않을 만한 높이
    // - 스크립트는 이 서버 출처에서 온 메시지만 받고(e.origin), 보낸 창이 그 iframe 일 때만 높이를 바꾼다. 같은 페이지에 여러 개를 넣어도
    //   한 번만 등록한다(전역 표시)
    // - sandbox: 넣은 사이트를 이 화면이 다른 곳으로 옮기지 못하게 막고, 필요한 것만 연다 — 30초 갱신(scripts, same-origin: 자기 서버에 묻기),
    //   과제 화면 새 탭(popups, popups-to-escape-sandbox: 새 탭은 제한 없이)
    // - referrerpolicy=no-referrer: 주간 업무 문서 주소를 이 서버 로그에 남기지 않는다
    function tagOf(kind) {
        var title = document.getElementById(group ? 'group-name' : 'p-title').textContent.trim() + ' · ' + kind.label;
        return '<iframe src="' + urlOf(kind) + '" title="' + App.esc(title) + '" data-gantt-embed'
            + ' style="display:block; width:100%; height:' + kind.height + 'px; border:0;" loading="lazy" referrerpolicy="no-referrer"'
            + ' sandbox="allow-scripts allow-same-origin allow-popups allow-popups-to-escape-sandbox"></iframe>\n'
            + '<script>(function(){var o="' + location.origin + '",k="__ganttEmbed"+o;if(window[k])return;window[k]=1;'
            + 'addEventListener("message",function(e){if(e.origin!==o||!e.data||e.data.type!=="gantt-scheduler-embed")return;'
            + 'document.querySelectorAll("iframe[data-gantt-embed]").forEach(function(f){if(f.contentWindow===e.source)f.style.height=e.data.height+"px";});});})();</script>';
    }

    btn.addEventListener('click', function () {
        var kind = KINDS[0];
        var sheet = null;
        var form = null;        // 시트의 폼 — onOpen 이 App.sheet 가 돌려주기 전에 불리므로 거기서 받는다
        App.sheet({
            title: '임베드 주소 복사',
            wide: true,
            html:
                '<div class="embed-share">' +
                '<div class="embed-choices" role="radiogroup" aria-label="넣을 화면">' + KINDS.map(function (k, n) {
                    return '<label class="embed-choice"><img src="' + App.url(k.img) + '" alt="' + App.esc(k.label) + ' 샘플" loading="lazy" />' +
                        '<span class="embed-choice-label"><input type="radio" name="embedKind" value="' + k.key + '"' + (n === 0 ? ' checked' : '') + ' />' +
                        '<b>' + App.esc(k.label) + '</b><span class="muted">' + App.esc(k.note) + '</span></span></label>';
                }).join('') + '</div>' +
                '<div class="embed-actions">' +
                '<button type="button" class="btn primary" data-copy="tag">' + App.icon('copy') + '태그 복사</button>' +
                '<button type="button" class="btn" data-copy="url">' + App.icon('link') + '주소 복사</button>' +
                '<span class="muted">태그는 사이트 본문 HTML 에 붙여 넣습니다. 높이는 내용에 맞춰 자동으로 바뀝니다.</span></div>' +
                // 클립보드가 막힌 환경(http 사내망의 일부 브라우저)에서만 글을 보여 직접 복사하게 한다
                '<div class="field" data-copy-fallback hidden><span class="label">복사가 막혀 있습니다. 아래 글을 Ctrl+C 로 복사해 주세요</span><textarea readonly rows="4"></textarea></div>' +
                '<p class="form-note">' + App.icon('alert') + '<span>사내 사이트 어디에나 넣을 수 있습니다(관리자가 넣을 수 있는 사이트를 제한했다면 그 사이트만). 읽기 전용이며 바뀐 내용은 30초 안에 반영됩니다.</span></p>' +
                '</div>',
            onOpen: function (f, sh) { form = f; sheet = sh; wire(); },
        });
        function wire() {
            form.addEventListener('change', function (e) {
                if (e.target.name !== 'embedKind') return;
                kind = KINDS.filter(function (x) { return x.key === e.target.value; })[0] || KINDS[0];
                form.querySelector('[data-copy-fallback]').hidden = true;
                // 고르기만 바꾼 것은 '입력을 바꿨다'가 아니다 — 닫을 때 버릴지 묻지 않게
                sheet.markClean();
            });
            form.addEventListener('click', function (e) {
                var c = e.target.closest('[data-copy]');
                if (!c) return;
                var isUrl = c.getAttribute('data-copy') === 'url';
                var text = isUrl ? urlOf(kind) : tagOf(kind);
                var fallback = form.querySelector('[data-copy-fallback]');
                App.copyText(text).then(function (ok) {
                    fallback.hidden = ok;
                    if (ok) { App.toast(isUrl ? '주소를 복사했습니다.' : '태그를 복사했습니다.'); return; }
                    var ta = fallback.querySelector('textarea');
                    ta.value = text;
                    ta.focus();
                    ta.select();
                    sheet.markClean();      // 보여 주려고 채운 글이라 닫을 때 버릴지 묻지 않게
                });
            });
        }
    });
})();
