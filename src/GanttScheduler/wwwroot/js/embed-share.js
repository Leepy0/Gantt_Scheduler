// 과제 상세의 '임베드 주소' 단추: 주간 업무 사이트 등에 넣을 임베드 화면(프로젝트 일정 간트 / 전체 일정 표)을 고르고
// 주소와 iframe 태그를 복사한다. 고르는 칸은 샘플 그림 두 장을 가로로 놓고 그 아래 라디오로 고른다(사용자가 정한 모양 —
// 실제 화면을 띄우는 것보다 한눈에 비교된다). 주소는 서버 주소(location.origin)로 만든다 — 사용자가 지금 여는 주소가
// 다른 PC 에서도 열리는 주소이기 때문이다. 넣는 사이트를 허용 출처(Embed:FrameAncestors)에 넣는 일은 관리자 몫이라 안내만 한다
(function () {
    'use strict';
    var btn = document.getElementById('embed-btn');
    if (!btn || !window.App) return;

    var KINDS = [
        { key: 'gantt', page: 'Gantt', label: '프로젝트 일정', note: '간트 + 이번 주 변경', height: 600, img: '/img/embed-gantt.png' },
        { key: 'schedule', page: 'Schedule', label: '전체 일정', note: '단계별 계획 일정·완료 일자 표', height: 180, img: '/img/embed-schedule.png' },
    ];

    function urlOf(kind) {
        return location.origin + App.url('/Embed/' + kind.page + '?project=' + btn.getAttribute('data-embed-project'));
    }
    function tagOf(kind, height) {
        return '<iframe src="' + urlOf(kind) + '" style="width:100%; height:' + height + 'px; border:0;" loading="lazy" title="'
            + App.esc(document.getElementById('p-title').textContent.trim() + ' ' + kind.label) + '"></iframe>';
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
                '<label class="field"><span class="label">주소</span><div class="embed-copy"><input type="text" readonly data-embed-url />' +
                '<button type="button" class="btn" data-copy="url">' + App.icon('copy') + '주소 복사</button></div></label>' +
                '<label class="field"><span class="label">iframe 태그 (사이트 본문 HTML 에 붙여넣기)</span><div class="embed-copy"><textarea readonly rows="3" data-embed-tag></textarea>' +
                '<button type="button" class="btn" data-copy="tag">' + App.icon('copy') + '태그 복사</button></div></label>' +
                '<p class="form-note">' + App.icon('alert') + '<span>다른 사이트에 넣으려면 관리자가 그 사이트 주소를 서버의 허용 출처(Embed:FrameAncestors)에 넣어야 합니다. 읽기 전용이며 바뀐 내용은 30초 안에 반영됩니다.</span></p>' +
                '</div>',
            onOpen: function (f, sh) { form = f; sheet = sh; wire(); fill(); },
        });
        function fill() {
            form.querySelector('[data-embed-url]').value = urlOf(kind);
            form.querySelector('[data-embed-tag]').value = tagOf(kind, kind.height);
        }
        function wire() {
            form.addEventListener('change', function (e) {
                if (e.target.name !== 'embedKind') return;
                kind = KINDS.filter(function (x) { return x.key === e.target.value; })[0] || KINDS[0];
                fill();
                // 고르기만 바꾼 것은 '입력을 바꿨다'가 아니다 — 닫을 때 버릴지 묻지 않게
                sheet.markClean();
            });
            form.addEventListener('click', function (e) {
                var c = e.target.closest('[data-copy]');
                if (!c) return;
                var field = form.querySelector(c.getAttribute('data-copy') === 'url' ? '[data-embed-url]' : '[data-embed-tag]');
                App.copyText(field.value).then(function (ok) {
                    if (ok) App.toast(c.getAttribute('data-copy') === 'url' ? '주소를 복사했습니다.' : 'iframe 태그를 복사했습니다.');
                    else { field.focus(); field.select(); App.toast('복사가 막혀 있습니다. 선택된 글을 Ctrl+C 로 복사해 주세요.', 'error'); }
                });
            });
        }
    });
})();
