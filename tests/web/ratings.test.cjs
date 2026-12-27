'use strict';
// Web client tests (node --test tests/web): Web/ratings.js runs in a fresh vm context per test, on tests/web/minidom.cjs
// with a mocked ApiClient and fetch. Covers docs/REVIEW.md A11Y-1 (popup focus) and WEB-2 (no request storms).
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createDom } = require('./minidom.cjs');

const WEB = path.join(__dirname, '..', '..', 'src', 'Jellyfin.Plugin.RatingsRecs', 'Web');
const SCRIPT = fs.readFileSync(path.join(WEB, 'ratings.js'), 'utf8');
const EXPOSE = 'window.__ratingsRecs = { version: BOOT.version, scan: scan };';
const STRINGS = { en: JSON.parse(fs.readFileSync(path.join(WEB, 'i18n', 'en.json'), 'utf8')) };
const USER = 'cccccccccccccccccccccccccccccccc';
const ITEM = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
const PREFS = { seriesMode: 'Series', canChooseSeriesMode: true, defaultSeriesMode: 'Series', userSeriesMode: null };

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// Starts the script on a page. route(method, url) -> { status, body } answers the plugin API.
function load(t, { hash, page, route, hover = true, boot = {} }) {
    assert.ok(SCRIPT.includes(EXPOSE), 'ratings.js no longer exposes window.__ratingsRecs as the tests expect');
    const { document, MutationObserver, fragment } = createDom();
    const requests = [];
    const timers = new Set();
    const windowListeners = {};
    const sandbox = {
        document,
        MutationObserver,
        console: { info() {}, log() {}, warn() {}, error() {} },
        navigator: { language: 'en' },
        innerWidth: 1280,
        location: { hash, search: '', pathname: '/web/' },
        matchMedia: () => ({ matches: hover }),
        addEventListener: (type, fn) => { (windowListeners[type] = windowListeners[type] || []).push(fn); },
        setTimeout: (fn, ms) => { const id = setTimeout(() => { timers.delete(id); fn(); }, ms); timers.add(id); return id; },
        clearTimeout: (id) => { clearTimeout(id); timers.delete(id); },
        fetch: (url, init) => {
            const method = (init && init.method) || 'GET';
            requests.push({ method, url });
            // route may also give a promise: an answer that arrives later, after something else happened.
            return Promise.resolve(/RatingsRecs\/Preferences$/.test(url) ? { status: 200, body: PREFS } : route(method, url)).then((answer) => {
                const r = answer || { status: 404, body: null };
                return { ok: r.status >= 200 && r.status < 300, status: r.status, json: () => Promise.resolve(r.body) };
            });
        },
        ApiClient: {
            accessToken: () => 'token',
            getCurrentUserId: () => sandbox.__user || USER,
            getUrl: (p) => 'http://server/' + p,
            serverId: () => 'server1',
            getItem: () => Promise.resolve({ Type: 'Movie' }),
            getScaledImageUrl: (id) => 'http://server/Items/' + id + '/Images/Primary',
        },
        RatingsRecsBootstrap: Object.assign({ version: '1.0.0.0', enabled: true, levelNames: {}, strings: STRINGS, homeRows: 'script', homeRowSize: 20, similarRow: true, similarRowSize: 12, menuEntry: true }, boot),
    };
    sandbox.window = sandbox;
    t.after(() => { timers.forEach((id) => clearTimeout(id)); timers.clear(); });

    document.body.appendChild(fragment('<div class="skinHeader"><h3 class="pageTitle">x</h3></div>'));
    const pages = fragment('<div class="mainAnimatedPages"></div>');
    document.body.appendChild(pages);
    pages.appendChild(fragment(page));

    vm.createContext(sandbox);
    vm.runInContext(SCRIPT.replace(EXPOSE, 'window.__ratingsRecs = { version: BOOT.version, scan: scan, state: state };'), sandbox, { filename: 'ratings.js' });
    return {
        document,
        fragment,
        requests,
        state: sandbox.__ratingsRecs.state,
        scan: sandbox.__ratingsRecs.scan,
        setUser: (id) => { sandbox.__user = id; },
        setHash: (value) => { sandbox.location.hash = value; },
        count: (re) => requests.filter((r) => re.test(r.url)).length,
        fireWindow: (type) => (windowListeners[type] || []).forEach((fn) => fn({ type })),
    };
}

async function until(check, ms = 2000) {
    const end = Date.now() + ms;
    while (!check()) {
        if (Date.now() > end) {
            assert.fail('timed out waiting for the page');
        }

        await sleep(20);
    }
}

// Changes the page every `ms`, like the TV layout clock (outside the header and the now-playing bar).
function ticker(t, env, ms) {
    const node = env.fragment('<div class="tvClock"></div>');
    env.document.body.appendChild(node);
    let n = 0;
    const id = setInterval(() => { node.textContent = String(n++); }, ms);
    t.after(() => clearInterval(id));
    return id;
}

/* ---------- A11Y-1: the rating popup keeps the focus order ---------- */

const DETAIL_PAGE = '<div class="page itemDetailPage"><div class="detailPagePrimaryContainer"><div class="mainDetailButtons">'
    + '<button is="emby-ratingbutton" class="btnUserRating detailButton" data-id="' + ITEM + '" data-isfavorite="false"></button>'
    + '<button class="btnMore detailButton"></button></div></div><div class="detailPageContent"></div></div>';

function detailRoute(method, url) {
    if (/RatingsRecs\/Ratings\?itemIds=/.test(url)) { return { status: 200, body: [] }; }
    if (/RatingsRecs\/Ratings\//.test(url) && method === 'PUT') { return { status: 200, body: { itemId: ITEM, value: 1 } }; }
    if (/RatingsRecs\/Similar\//.test(url)) { return { status: 200, body: { Items: [] } }; }
    return null;
}

async function detail(t, options) {
    const env = load(t, Object.assign({ hash: '#/details?id=' + ITEM + '&serverId=server1', page: DETAIL_PAGE, route: detailRoute }, options));
    await until(() => env.document.querySelector('.mainDetailButtons .rr-rating .rr-toggle'));
    const root = env.document.querySelector('.mainDetailButtons .rr-rating');
    return { env, root, toggle: root.querySelector('.rr-toggle'), bar: root.__rrBar };
}

const isOpen = (w) => !w.bar.hidden && w.env.document.body.contains(w.bar) && !w.root.contains(w.bar);
const isClosed = (w) => w.bar.hidden && w.root.contains(w.bar);
const focused = (w) => w.env.document.activeElement;

test('A11Y-1: a keyboard click opens the popup with the focus on a level', async (t) => {
    const w = await detail(t);
    w.toggle.focus();
    w.toggle.dispatchEvent({ type: 'click', detail: 0 });
    assert.ok(isOpen(w));
    assert.equal(w.toggle.getAttribute('aria-expanded'), 'true');
    assert.ok(focused(w).classList.contains('rr-level'));
    assert.ok(w.bar.contains(focused(w)));
});

test('A11Y-1: Tab and Escape close the popup and give the focus back to the toggle', async (t) => {
    const w = await detail(t);
    for (const key of ['Tab', 'Escape']) {
        w.toggle.focus();
        w.toggle.dispatchEvent({ type: 'click', detail: 0 });
        focused(w).dispatchEvent({ type: 'keydown', key });
        assert.ok(isClosed(w), key + ' closes the popup');
        assert.equal(focused(w), w.toggle, key + ' leaves the focus on the toggle');
        assert.equal(w.toggle.getAttribute('aria-expanded'), 'false');
    }
});

test('A11Y-1: choosing a level with the mouse while the focus is inside returns it to the toggle', async (t) => {
    const w = await detail(t);
    w.toggle.focus();
    w.toggle.dispatchEvent({ type: 'click', detail: 0 });
    const good = w.bar.querySelector('.rr-level[data-value="1"]');
    good.focus();
    good.dispatchEvent({ type: 'click', detail: 1 });
    assert.ok(isClosed(w));
    assert.equal(focused(w), w.toggle, 'focus must not fall to the end of <body>');
    await until(() => w.env.requests.some((r) => r.method === 'PUT'));
});

test('A11Y-1: arrow keys move the focus between levels without leaving the popup', async (t) => {
    const w = await detail(t);
    w.toggle.dispatchEvent({ type: 'click', detail: 0 });
    const levels = w.bar.querySelectorAll('.rr-level');
    assert.equal(focused(w), levels[0]);
    focused(w).dispatchEvent({ type: 'keydown', key: 'ArrowRight' });
    assert.equal(focused(w), levels[1]);
    assert.equal(levels[1].tabIndex, 0);
    assert.equal(levels[0].tabIndex, -1);
    focused(w).dispatchEvent({ type: 'keydown', key: 'End' });
    assert.equal(focused(w), levels[3]);
    assert.ok(isOpen(w));
});

test('A11Y-1: on a touch screen a tap opens the popup with the focus on a level', async (t) => {
    const w = await detail(t, { hover: false });
    w.toggle.dispatchEvent({ type: 'click', detail: 1 });
    assert.ok(isOpen(w));
    assert.ok(w.bar.contains(focused(w)), 'a screen reader user needs the focus inside the popup');
});

test('A11Y-1: scrolling keeps the popup open while it holds the focus, and closes it otherwise', async (t) => {
    const w = await detail(t);
    w.toggle.dispatchEvent({ type: 'click', detail: 0 });
    w.env.fireWindow('scroll');
    assert.ok(isOpen(w), 'a screen reader scrolling to the focused level must not close the popup');

    focused(w).dispatchEvent({ type: 'keydown', key: 'Escape' });
    w.toggle.dispatchEvent({ type: 'click', detail: 1 });
    assert.ok(isOpen(w), 'mouse click opens without moving the focus');
    w.env.document.body.focus();
    w.env.fireWindow('scroll');
    assert.ok(isClosed(w));
});

/* ---------- WEB-2: empty or failed answers are not requested again on every DOM change ---------- */

const HOME_PAGE = '<div class="page homePage"><div class="homeSectionsContainer"><div class="verticalSection section0"></div></div></div>';
const SIMILAR_PAGE = '<div class="page itemDetailPage"><div class="detailPageContent"><div id="similarCollapsible" class="verticalSection"></div></div></div>';

for (const [name, status, body] of [['empty', 200, { Items: [], Status: 'Ready' }], ['failed', 500, null], ['computing', 200, { Items: [], Status: 'Computing' }]]) {
    test('WEB-2: home rows with a ' + name + ' answer are requested once while the page keeps changing', async (t) => {
        const env = load(t, { hash: '#/home', page: HOME_PAGE, route: (m, u) => (/Recommendations|RateThese/.test(u) ? { status, body } : null) });
        await until(() => env.count(/RatingsRecs\/Recommendations/) > 0);
        ticker(t, env, 40);
        await sleep(1200);
        assert.equal(env.count(/RatingsRecs\/Recommendations/), 1);
    });

    test('WEB-2: the similar row with a ' + name + ' answer is requested once while the page keeps changing', async (t) => {
        const env = load(t, { hash: '#/details?id=' + ITEM + '&serverId=server1', page: SIMILAR_PAGE, route: (m, u) => (/RatingsRecs\/Similar\//.test(u) ? { status, body } : null) });
        await until(() => env.count(/RatingsRecs\/Similar\//) > 0);
        ticker(t, env, 40);
        await sleep(1200);
        assert.equal(env.count(/RatingsRecs\/Similar\//), 1);
    });
}

test('WEB-2: a failed answer is requested again after the back-off', { timeout: 15000 }, async (t) => {
    const env = load(t, { hash: '#/details?id=' + ITEM + '&serverId=server1', page: SIMILAR_PAGE, route: (m, u) => (/RatingsRecs\/Similar\//.test(u) ? { status: 500, body: null } : null) });
    await until(() => env.count(/RatingsRecs\/Similar\//) > 0);
    await until(() => env.count(/RatingsRecs\/Similar\//) > 1, 7000);
    assert.equal(env.count(/RatingsRecs\/Similar\//), 2);
});

test('scope: an item outside the included libraries keeps its heart and gets no selector', async (t) => {
    const route = (m, u) => (/RatingsRecs\/Ratings\?itemIds=/.test(u) ? { status: 200, body: [{ itemId: ITEM, value: null, inScope: false }] } : detailRoute(m, u));
    const env = load(t, { hash: '#/details?id=' + ITEM + '&serverId=server1', page: DETAIL_PAGE, route });
    await until(() => env.document.querySelector('.mainDetailButtons [data-rr-skip]'));
    assert.equal(env.document.querySelector('.mainDetailButtons .rr-rating'), null);
    assert.equal(env.document.querySelector('.mainDetailButtons .rr-hidden-heart'), null);
    assert.equal(env.state.ratings[ITEM], false);
    // No "Similar, picked for you" either: the server would refuse, and the row would be asked for again and again.
    await sleep(300);
    assert.equal(env.count(/RatingsRecs\/Similar\//), 0);
});

test('accounts: an answer that arrives after another account signed in is not shown', async (t) => {
    let answer;
    const late = new Promise((resolve) => { answer = resolve; });
    const items = { Items: [{ Id: ITEM, Name: 'Film', Type: 'Movie' }], Explanations: [] };
    let asked = 0;
    const route = (m, u) => {
        if (/RatingsRecs\/Recommendations/.test(u)) {
            asked++;
            return asked === 1 ? late.then(() => ({ status: 200, body: items })) : { status: 200, body: { Items: [] } };
        }

        return /RatingsRecs\/RateThese/.test(u) ? { status: 200, body: { Items: [] } } : detailRoute(m, u);
    };
    const env = load(t, { hash: '#/home', page: HOME_PAGE, route });
    await until(() => asked === 1);
    env.setUser('dddddddddddddddddddddddddddddddd');
    answer();
    // Not even until the next scan notices the new account.
    await sleep(20);
    assert.equal(env.document.querySelector('.rr-home-rows'), null);
    await sleep(300);
    assert.equal(env.document.querySelector('.rr-home-rows'), null);
    env.scan();
    await until(() => asked === 2);
    await sleep(100);
    assert.equal(env.document.querySelector('.rr-home-rows'), null);
});

test('scan: a failing part does not stop the item page selector', async (t) => {
    const env = load(t, { hash: '#/details?id=' + ITEM + '&serverId=server1', page: DETAIL_PAGE, route: detailRoute });
    const drawer = env.fragment('<div class="mainDrawer"><a class="navMenuOption" href="#/home"></a></div>');
    Object.defineProperty(drawer.querySelector('a'), 'parentNode', { get() { throw new Error('boom'); } });
    env.document.body.appendChild(drawer);
    await until(() => env.document.querySelector('.mainDetailButtons .rr-rating .rr-toggle'));
});

const CARD = (heart) => '<div class="page libraryPage"><div class="card" data-id="' + ITEM + '" data-type="Movie"><div class="cardScalable">'
    + '<div class="cardOverlayContainer"><div class="cardOverlayButton-br">' + heart + '<button class="cardOverlayButton" data-action="menu"></button></div></div></div></div></div>';
const LEGACY_HEART = '<button is="emby-ratingbutton" class="cardOverlayButton itemAction" data-id="' + ITEM + '" data-itemtype="Movie" data-isfavorite="false"></button>';
const REACT_HEART = '<button class="cardOverlayButton itemAction" data-action="none"><svg data-testid="FavoriteIcon"></svg></button>';

for (const [name, heart] of [['string-built', LEGACY_HEART], ['React', REACT_HEART]]) {
    test('cards: a ' + name + ' card gets a rating button in the heart\'s place', async (t) => {
        const env = load(t, { hash: '#/movies', page: CARD(heart), route: detailRoute });
        await until(() => env.document.querySelector('.card .rr-card-rating .rr-toggle'));
        const buttons = env.document.querySelector('.cardOverlayButton-br').children;
        assert.ok(buttons[0].classList.contains('rr-hidden-heart'));
        assert.ok(buttons[1].classList.contains('rr-card-rating'));
        assert.equal(env.document.querySelectorAll('.card .rr-card-rating').length, 1);
    });
}

test('cards: a rated card shows a coloured badge and the rating on its button', async (t) => {
    const route = (m, u) => (/RatingsRecs\/Ratings\?itemIds=/.test(u) ? { status: 200, body: [{ itemId: ITEM, value: -1 }] } : detailRoute(m, u));
    const env = load(t, { hash: '#/movies', page: CARD(LEGACY_HEART), route });
    await until(() => env.document.querySelector('.card .rr-badge'));
    assert.ok(env.document.querySelector('.card .rr-badge').classList.contains('rr-val-watchable'));
    await until(() => env.document.querySelector('.card .rr-card-rating .rr-toggle.rr-val-watchable'));
});

test('cards: a card outside the included libraries keeps its heart', async (t) => {
    const route = (m, u) => (/RatingsRecs\/Ratings\?itemIds=/.test(u) ? { status: 200, body: [{ itemId: ITEM, value: null, inScope: false }] } : detailRoute(m, u));
    const env = load(t, { hash: '#/movies', page: CARD(LEGACY_HEART), route });
    await until(() => env.state.ratings[ITEM] === false);
    await until(() => !env.document.querySelector('.card .rr-hidden-heart'));
    assert.equal(env.document.querySelector('.card .rr-card-rating'), null);
});

test('home: Continue Watching, Next Up and My Media come first, the rest keeps its order', async (t) => {
    const sections = [0, 1, 2, 3, 4, 5, 6].map((i) => '<div class="verticalSection section' + i + '"></div>').join('');
    const route = (m, u) => (/RatingsRecs\/(Recommendations|RateThese)/.test(u) ? { status: 200, body: { Items: [] } } : detailRoute(m, u));
    const env = load(t, { hash: '#/home', page: '<div class="page homePage"><div class="homeSectionsContainer">' + sections + '</div></div>', route });
    const order = () => Array.prototype.map.call(env.document.querySelector('.homeSectionsContainer').children, (c) => c.className.replace('verticalSection ', '')).join(' ');
    await until(() => order() === 'section1 section5 section0 section2 section3 section4 section6');
});

test('home: rows use native cards with a hover overlay and a rating button in the heart slot', async (t) => {
    const sections = '<div class="verticalSection section0"></div>';
    const items = { Items: [{ Id: ITEM, Name: 'Film', Type: 'Movie', MediaType: 'Video', ProductionYear: 1999, UserData: { Played: false } }], Explanations: [] };
    const route = (m, u) => (/RatingsRecs\/Recommendations/.test(u) ? { status: 200, body: items } : /RatingsRecs\/RateThese/.test(u) ? { status: 200, body: { Items: [] } } : detailRoute(m, u));
    const env = load(t, { hash: '#/home', page: '<div class="page homePage"><div class="homeSectionsContainer">' + sections + '</div></div>', route });
    await until(() => env.document.querySelector('.rr-home-rows .card .rr-card-rating .rr-toggle'));
    const card = env.document.querySelector('.rr-home-rows .card');
    assert.equal(card.getAttribute('data-type'), 'Movie');
    assert.equal(card.parentNode.getAttribute('is'), 'emby-itemscontainer');
    assert.equal(card.parentNode.parentNode.getAttribute('is'), 'emby-scroller');
    assert.ok(card.querySelector('.cardOverlayContainer [data-action="resume"]'));
    assert.ok(card.querySelector('.cardOverlayButton-br [data-action="menu"]'));
    assert.equal(card.querySelector('.cardOverlayButton-br').children[0].getAttribute('is'), 'emby-playstatebutton');
});

test('home: if the native row cannot be built, the simple row is shown instead', async (t) => {
    const items = { Items: [{ Id: ITEM, Name: 'Film', Type: 'Movie' }], Explanations: [] };
    const route = (m, u) => (/RatingsRecs\/Recommendations/.test(u) ? { status: 200, body: items } : /RatingsRecs\/RateThese/.test(u) ? { status: 200, body: { Items: [] } } : detailRoute(m, u));
    const env = load(t, { hash: '#/home', page: '<div class="page homePage"><div class="homeSectionsContainer"><div class="verticalSection section0"></div></div></div>', route });
    const create = env.document.createElement.bind(env.document);
    env.document.createElement = (tag) => { if (tag === 'bdi') { throw new Error('boom'); } return create(tag); };
    await until(() => env.document.querySelector('.rr-home-rows .rr-row .rr-card'));
    assert.equal(env.document.querySelector('.rr-home-rows .rr-native-card'), null);
});

/* ---------- taste quiz ---------- */

const QUIZ_CARDS = ['a', 'b'].map((x, i) => ({ itemId: (x + '0').repeat(16), name: 'Film ' + x, year: 2000 + i, type: i ? 'Series' : 'Movie', genres: ['Drama', 'Crime'], overview: 'About ' + x }));
const quizInfo = (extra) => Object.assign({ enabled: true, status: 'open', run: 1, rated: 0, shown: 0, target: 10, maxCards: 30, canExtend: true, prompt: true, ended: false, canUndo: false, cards: [] }, extra);

function quizEnv(t, handlers, options) {
    const posted = [];
    const route = (method, url) => {
        if (/RatingsRecs\/(Recommendations|RateThese)/.test(url)) { return { status: 200, body: { Items: [] } }; }
        const match = /RatingsRecs\/Quiz\/(\w+)/.exec(url);
        if (!match) { return detailRoute(method, url); }
        posted.push(match[1]);
        const answer = (handlers[match[1]] || (() => ({ status: 404, body: null })))(posted);
        return typeof answer.status === 'number' ? answer : { status: 200, body: answer };
    };
    const env = load(t, Object.assign({ hash: '#/home', page: HOME_PAGE, route, boot: { quiz: true } }, options));
    return { env, posted, find: (sel) => env.document.querySelector(sel) };
}

test('quiz: opens on the home screen when it is due and shows one title with five answers', async (t) => {
    const q = quizEnv(t, { State: () => quizInfo(), Next: () => quizInfo({ cards: QUIZ_CARDS }) });
    await until(() => q.find('.rr-quiz .rr-quiz-card'));
    assert.equal(q.find('.rr-quiz').getAttribute('role'), 'dialog');
    assert.equal(q.find('.rr-quiz-name').textContent, 'Film a');
    assert.equal(q.find('.rr-quiz-meta').textContent, '2000 · Movie · Drama · Crime');
    assert.equal(q.env.document.querySelectorAll('.rr-quiz-answer').length, 5);
    assert.equal(q.find('.rr-quiz-progress').textContent, 'Rated 0 of 10');
    assert.ok(q.find('.rr-quiz-answers').contains(q.env.document.activeElement));
    assert.deepEqual(q.posted, ['State', 'Next']);
});

test('quiz: stays closed when it is not due, switched off or away from home', async (t) => {
    const notDue = quizEnv(t, { State: () => quizInfo({ prompt: false }) });
    await until(() => notDue.posted.length === 1);
    const off = quizEnv(t, { State: () => quizInfo() }, { boot: { quiz: false } });
    const away = quizEnv(t, { State: () => quizInfo() }, { hash: '#/movies' });
    await new Promise((resolve) => setTimeout(resolve, 300));
    assert.equal(notDue.find('.rr-quiz'), null);
    assert.deepEqual(notDue.posted, ['State']);
    assert.deepEqual(off.posted, []);
    assert.deepEqual(away.posted, []);
});

test('quiz: an answer is saved at once and the next title is shown; key 5 means not seen', async (t) => {
    const q = quizEnv(t, {
        State: () => quizInfo(),
        Next: (posted) => (posted.filter((p) => p === 'Next').length === 1 ? quizInfo({ cards: QUIZ_CARDS }) : quizInfo({ rated: 1, shown: 2, canUndo: true, ended: true })),
        Answer: (posted) => quizInfo({ rated: 1, shown: posted.filter((p) => p === 'Answer').length, canUndo: true }),
    });
    await until(() => q.find('.rr-quiz-good'));
    q.find('.rr-quiz-good').dispatchEvent({ type: 'click' });
    await until(() => q.find('.rr-quiz-name').textContent === 'Film b');
    assert.equal(q.find('.rr-quiz-progress').textContent, 'Rated 1 of 10');
    assert.equal(q.find('.rr-quiz-undo').disabled, false);
    q.env.document.body.dispatchEvent({ type: 'keydown', key: '5' });
    await until(() => q.find('.rr-quiz-done'));
    assert.ok(q.find('.rr-quiz-more'));
    assert.deepEqual(q.posted, ['State', 'Next', 'Answer', 'Answer', 'Next']);
});

test('quiz: Escape postpones it and Done finishes it; both close the dialog', async (t) => {
    const later = quizEnv(t, { State: () => quizInfo(), Next: () => quizInfo({ cards: QUIZ_CARDS }), Finish: () => quizInfo({ status: 'skipped' }) });
    await until(() => later.find('.rr-quiz-card'));
    later.env.document.body.dispatchEvent({ type: 'keydown', key: 'Escape' });
    await until(() => !later.find('.rr-quiz'));
    assert.equal(later.posted[later.posted.length - 1], 'Finish');

    const done = quizEnv(t, {
        State: (posted) => quizInfo({ ready: posted.filter((p) => p === 'State').length > 2 }),
        Next: () => quizInfo({ rated: 10, shown: 10, ended: true }),
        Finish: () => quizInfo({ status: 'done' }),
    });
    await until(() => done.find('.rr-quiz-done'));
    assert.equal(done.find('.rr-quiz-end').textContent, 'You rated 10 titles. Your recommendations are being prepared.');
    done.find('.rr-quiz-done').dispatchEvent({ type: 'click' });
    await until(() => done.find('.rr-quiz [role="progressbar"]'));
    assert.equal(done.find('.rr-quiz-working').textContent, 'Personalizing your recommendations…');
    const before = done.env.count(/RatingsRecs\/Recommendations/);
    await until(() => !done.find('.rr-quiz'), 6000);
    assert.ok(done.posted.filter((p) => p === 'State').length >= 3);
    assert.ok(done.posted.includes('Finish'));
    await until(() => done.env.count(/RatingsRecs\/Recommendations/) > before, 4000);
});

test('quiz: Undo asks the last title again', async (t) => {
    const q = quizEnv(t, {
        State: () => quizInfo(),
        Next: () => quizInfo({ cards: QUIZ_CARDS }),
        Answer: () => quizInfo({ rated: 1, shown: 1, canUndo: true }),
        Undo: () => quizInfo({ cards: QUIZ_CARDS }),
    });
    await until(() => q.find('.rr-quiz-hate'));
    q.find('.rr-quiz-hate').dispatchEvent({ type: 'click' });
    await until(() => q.find('.rr-quiz-name').textContent === 'Film b');
    q.env.document.body.dispatchEvent({ type: 'keydown', key: 'u' });
    await until(() => q.find('.rr-quiz-name').textContent === 'Film a');
    assert.equal(q.find('.rr-quiz-undo').disabled, true);
});

test('quiz: a failed answer closes the dialog instead of leaving the page blocked', async (t) => {
    const q = quizEnv(t, { State: () => quizInfo(), Next: () => quizInfo({ cards: QUIZ_CARDS }), Answer: () => ({ status: 500, body: null }) });
    await until(() => q.find('.rr-quiz-good'));
    q.find('.rr-quiz-good').dispatchEvent({ type: 'click' });
    await until(() => !q.find('.rr-quiz'));
});

test('quiz: nothing to ask on a fresh run means no dialog', async (t) => {
    const q = quizEnv(t, { State: () => quizInfo(), Next: () => quizInfo({ ended: true }) });
    await until(() => q.posted.length === 2);
    await new Promise((resolve) => setTimeout(resolve, 200));
    assert.equal(q.find('.rr-quiz'), null);
});

test('quiz: once enough titles are rated, Done replaces Maybe later while the quiz goes on', async (t) => {
    const q = quizEnv(t, { State: () => quizInfo(), Next: () => quizInfo({ rated: 12, shown: 14, cards: QUIZ_CARDS, canUndo: true }) });
    await until(() => q.find('.rr-quiz-card'));
    assert.equal(q.find('.rr-quiz-later').hidden, true);
    assert.equal(q.find('.rr-quiz-finish').hidden, false);
    assert.equal(q.find('.rr-quiz-finish').textContent, 'Done');
});

test('quiz: a second click on "Take the taste quiz" does not start a second run', async (t) => {
    let answer;
    const late = new Promise((resolve) => { answer = resolve; });
    const q = quizEnv(t, {
        State: () => quizInfo({ prompt: false }),
        Restart: () => late.then(() => quizInfo({ run: 2, cards: QUIZ_CARDS })),
    }, { hash: '#/ratingsrecs', page: '<div id="fallbackPage" class="page"></div>' });
    await until(() => q.find('.rr-quiz-retake'));
    q.find('.rr-quiz-retake').dispatchEvent({ type: 'click' });
    q.find('.rr-quiz-retake').dispatchEvent({ type: 'click' });
    answer();
    await until(() => q.find('.rr-quiz .rr-quiz-card'));
    q.find('.rr-quiz-retake').dispatchEvent({ type: 'click' });
    await sleep(100);
    assert.equal(q.posted.filter((p) => p === 'Restart').length, 1);
});

test('quiz: it does not open by itself over a page the user has moved on to', async (t) => {
    let answer;
    const late = new Promise((resolve) => { answer = resolve; });
    const q = quizEnv(t, { State: () => late.then(() => quizInfo()), Next: () => quizInfo({ cards: QUIZ_CARDS }) });
    await until(() => q.posted.length === 1);
    q.env.setHash('#/details?id=' + ITEM);
    answer();
    await sleep(300);
    assert.equal(q.find('.rr-quiz'), null);
    assert.deepEqual(q.posted, ['State']);
});

test('quiz: closed with Maybe later while an answer is on its way, it asks for no more titles', async (t) => {
    let answer;
    const late = new Promise((resolve) => { answer = resolve; });
    const q = quizEnv(t, {
        State: () => quizInfo(),
        Next: () => quizInfo({ cards: [QUIZ_CARDS[0]] }),
        Answer: () => late.then(() => quizInfo({ rated: 1, shown: 1, canUndo: true })),
        Finish: () => quizInfo({ status: 'skipped' }),
    });
    await until(() => q.find('.rr-quiz-good'));
    q.find('.rr-quiz-good').dispatchEvent({ type: 'click' });
    q.env.document.body.dispatchEvent({ type: 'keydown', key: 'Escape' });
    await until(() => !q.find('.rr-quiz'));
    answer();
    await sleep(300);
    assert.deepEqual(q.posted, ['State', 'Next', 'Answer', 'Finish']);
    assert.equal(q.find('.rr-quiz'), null);
});

test('quiz: keys the quiz does not use are left to the browser', async (t) => {
    const q = quizEnv(t, { State: () => quizInfo(), Next: () => quizInfo({ cards: QUIZ_CARDS }) });
    await until(() => q.find('.rr-quiz-card'));
    for (const key of ['F5', 'Enter', ' ', 'ArrowDown', '3DMode', '10']) {
        assert.equal(q.env.document.body.dispatchEvent({ type: 'keydown', key }), true, JSON.stringify(key) + ' keeps what the browser does');
    }

    assert.equal(q.env.document.body.dispatchEvent({ type: 'keydown', key: 'u' }), false);
    assert.ok(q.find('.rr-quiz-card'));
});

test('quiz: while Done is being saved, Tab finds no hidden button and Escape closes without postponing', async (t) => {
    const q = quizEnv(t, {
        State: () => quizInfo({ ready: false }),
        Next: () => quizInfo({ rated: 12, shown: 14, cards: QUIZ_CARDS, canUndo: true }),
        Finish: () => quizInfo({ status: 'done' }),
    });
    await until(() => q.find('.rr-quiz-card'));
    q.find('.rr-quiz-finish').dispatchEvent({ type: 'click' });
    await until(() => q.find('.rr-quiz [role="progressbar"]'));
    q.env.document.body.dispatchEvent({ type: 'keydown', key: 'Tab' });
    assert.ok(!q.find('.rr-quiz-foot').contains(q.env.document.activeElement));
    q.env.document.body.dispatchEvent({ type: 'keydown', key: 'Escape' });
    await until(() => !q.find('.rr-quiz'));
    await sleep(300);
    assert.equal(q.posted.filter((p) => p === 'Finish').length, 1);
});

test('quiz: another user signing in on the same page gets their own check', async (t) => {
    let second = false;
    const q = quizEnv(t, { State: () => quizInfo({ prompt: second }), Next: () => quizInfo({ cards: QUIZ_CARDS }) });
    await until(() => q.posted.length === 1);
    assert.equal(q.find('.rr-quiz'), null);
    second = true;
    q.env.setUser('dddddddddddddddddddddddddddddddd');
    q.env.scan();
    await until(() => q.find('.rr-quiz .rr-quiz-card'));
    assert.deepEqual(q.posted, ['State', 'State', 'Next']);
});
