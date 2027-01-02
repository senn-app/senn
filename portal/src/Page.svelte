<!-- The page for one data file. Nothing here sends anything. -->
<script lang="ts">
  import { onMount, tick } from 'svelte';
  import { slide } from 'svelte/transition';
  import Fold from './Fold.svelte';
  import Found from './Found.svelte';
  import Holds from './Holds.svelte';
  import Cards from './Cards.svelte';
  import { barFixed, goTo, goToRow, goToStart, lineFixed, quick } from './motion.ts';
  import { pageNav } from './nav.ts';
  import type { Part as Place } from './nav.ts';
  import type { Own } from './own-parts.ts';
  import Numbers from './Numbers.svelte';
  import MoreLines from './MoreLines.svelte';
  import Name from './Name.svelte';
  import { nameAsText } from './phrases.ts';
  import ReachMap from './ReachMap.svelte';
  import type { Finding, Part, Row, Says, Tile, View } from './read.ts';
  import Said from './Said.svelte';
  import { ownWords } from './signs.ts';
  import { currentQuestion, isRatedCritical, isRatedHigh, itemKey, openQuestions, saysOf, shownCount, start } from './state.ts';
  import type { Pick } from './state.ts';
  import Text from './Text.svelte';
  import Waiting from './Waiting.svelte';
  import { say, words } from './words.ts';
  import Worth from './Worth.svelte';

  interface Props {
    view: View;
    // null means: this is the example.
    own: Own | null;
  }
  const { view, own }: Props = $props();
  let given = $state(start());

  const isPart = (one: string): one is Place => (['question', 'worth', 'map', 'numbers'] as const).includes(one as Place);
  const normalized = (one: unknown): Place | null => {
    if (typeof one !== 'string' || !isPart(one)) {
      return null;
    }
    return one === 'worth' && view.worth.length === 0 ? null : one;
  };
  const partFromHash = (hash: string = location.hash): Place => normalized(hash.replace(/^#/, '')) ?? 'question';
  const firstHash = location.hash.replace(/^#/, '');
  const firstPart = partFromHash();
  let part = $state<Place>(firstPart);
  let landed = $state<Place | null>(normalized(firstHash) !== null ? firstPart : null);
  const scrolls = new Map<Place, number>();
  const lineHeight = (): number => lineFixed() ? (document.querySelector('.line-top')?.getBoundingClientRect().height ?? 0) : 0;
  const partStart = (one: Place): number => {
    // At the desk and on a normal phone Questions opens at the very top; when the bar scrolls away it opens below the bar.
    if (one === 'question' && (barFixed() || lineFixed())) {
      return 0;
    }
    const target = document.querySelector(`.view [data-part="${one}"]`);
    if (!target) {
      return 0;
    }
    return Math.max(0, window.scrollY + target.getBoundingClientRect().top - lineHeight() - 12);
  };
  // Where a part opens: the beginning with 12px above it; where it was left if lower; or the exact height in the history.
  // On a normal phone the bar and line stay, so a part opens at 0; at the desk a link opens its beginning.
  const partTop = (one: Place, saved: number | null = null, again = false): number => {
    const beginning = partStart(one);
    if (barFixed()) {
      return saved ?? (again ? 0 : (scrolls.get(one) ?? 0));
    }
    if (lineFixed()) {
      return saved ?? beginning;
    }
    if (saved !== null) {
      return saved;
    }
    if (again) {
      return beginning;
    }
    return Math.max(scrolls.get(one) ?? beginning, beginning);
  };
  interface Step {
    part: Place;
    scroll: number | null;
    current: string | null;
    moreOpen: boolean;
  }
  const questionKey = (one: unknown): string | null =>
    typeof one === 'string' && view.questions.some(question => question.key === one) ? one : null;
  // What the page shows now, for a step in the history: which part, which question on top, and whether the list of the others is open.
  const step = (one: Place = part, scroll: number | null = window.scrollY): Step => ({
    part: one,
    scroll,
    current: questionKey(given.current),
    moreOpen: given.moreOpen,
  });
  const remember = (before: Step = step()): void => {
    try {
      history.replaceState(before, '', location.href);
    } catch {
      // A browser that does not allow the address to be touched keeps the page as it is.
    }
  };
  const replaceStep = (one: Place, scroll: number): void => {
    try {
      history.replaceState(step(one, scroll), '', `#${one}`);
    } catch {
      if (location.hash !== `#${one}`) {
        location.hash = `#${one}`;
      }
    }
  };
  const push = (one: Place): void => {
    try {
      history.pushState(step(one, null), '', `#${one}`);
    } catch {
      location.hash = `#${one}`;
    }
  };
  const goPart = (one: Place, after?: () => void, before?: Step): void => {
    if (one === part && !after) {
      landed = one;
      if (one === 'question') {
        // Tapping Questions while on it is the page as it opened: the first open question, the list closed, at the top.
        given.current = null;
        given.moreOpen = false;
      }
      const top = partTop(one, null, true);
      scrolls.set(one, top);
      window.scrollTo({ top, behavior: 'instant' });
      document.getElementById(one)?.focus({ preventScroll: true });
      replaceStep(one, top);
      return;
    }
    remember(before);
    scrolls.set(part, window.scrollY);
    landed = one;
    part = one;
    push(one);
    void (async () => {
      await tick();
      if (after) {
        after();
      } else {
        const top = partTop(one);
        window.scrollTo({ top, behavior: 'instant' });
        document.getElementById(one)?.focus({ preventScroll: true });
      }
    })();
  };
  const fromLocation = (): void => {
    const state = history.state as Partial<Step> | null;
    const next = partFromHash();
    const statePart = normalized(state?.part);
    const same = statePart === next;
    const saved = same && typeof state?.scroll === 'number' ? state.scroll : null;
    const restoredCurrent = same ? questionKey(state?.current) : null;
    const restoredMore = same && state?.moreOpen === true;
    if (next === part && saved === null && restoredCurrent === questionKey(given.current) && restoredMore === given.moreOpen) {
      return;
    }
    if (next !== part) {
      scrolls.set(part, window.scrollY);
    }
    part = next;
    landed = next;
    given.current = restoredCurrent;
    given.moreOpen = restoredMore;
    void (async () => {
      await tick();
      const top = partTop(next, saved);
      window.scrollTo({ top, behavior: 'instant' });
    })();
  };
  onMount(() => {
    const restoration = history.scrollRestoration;
    // The page puts every height back itself, so the browser does not put the wrong one in its place.
    history.scrollRestoration = 'manual';
    window.addEventListener('popstate', fromLocation);
    window.addEventListener('hashchange', fromLocation);
    if (normalized(firstHash) !== null) {
      landed = part;
      void (async () => {
        await tick();
        const top = partTop(part);
        scrolls.set(part, top);
        window.scrollTo({ top, behavior: 'instant' });
      })();
    }
    return () => {
      history.scrollRestoration = restoration;
      window.removeEventListener('popstate', fromLocation);
      window.removeEventListener('hashchange', fromLocation);
    };
  });

  const open = $derived(openQuestions(given.answers, view));
  const current = $derived(currentQuestion(open, given.current));
  // What is one item in the note is one card.
  const asked = $derived(open.filter(question => question === current || (question.item !== null && question.item === current?.item)));
  // The card itself says then that nothing is sent.
  const hasLine = $derived(own !== null && asked.some(question => question.parts.some(part => given.picks.has(part.key))));
  const waiting = $derived(open.filter(question => !asked.includes(question)));
  const waitingCritical = $derived(waiting.filter(isRatedCritical).length);
  const waitingHigh = $derived(waiting.filter(isRatedHigh).length);
  const moreLabel = $derived(
    waitingCritical > 0
      ? waiting.length === 1 ? words.moreOneCritical : say(words.moreCritical, { count: waiting.length, critical: waitingCritical })
      : waitingHigh === 0
        ? waiting.length === 1 ? words.more.one : say(words.more.many, { count: waiting.length })
        : waiting.length === 1 ? words.moreOneHigh : say(words.moreHigh, { count: waiting.length, high: waitingHigh }));

  const doubt = $derived(view.tiles.find(tile => tile.key === 'open_questions')?.blind ?? null);
  const last = $derived.by(() => {
    const found = view.questions.find(question => question.parts.some(part => part.key === given.last));
    const part = found?.parts.find(one => one.key === given.last);
    const answer = part && given.answers.get(part.key);
    return answer ? { found, part, answer } : null;
  });
  const toFix = $derived([...view.findings.values()].flatMap(found =>
    found.parts.filter(part => saysOf(given.answers, part) === 'not_intended').map(part => ({ found, part }))));

  // As long as there was something to answer.
  const canAnswer = $derived(openQuestions(new Map(), view).length > 0);

  const without = <T>(all: ReadonlyMap<string, T>, key: string): ReadonlyMap<string, T> => new Map([...all].filter(([one]) => one !== key));
  const focusOn = async (id: string): Promise<void> => {
    await tick();
    goTo(id);
  };

  // The answers with a button. The file says which ones there are, and on the page for somebody's own server each needs its line.
  const answersFor = (part: Part): Says[] => view.answers.filter(says => own === null || own.lineOf(part, says) !== null);
  const pickId = (part: Part): string => `pick-${answersFor(part)[0]}-${part.key}`;

  const onpick = (says: Says, part: Part): void => {
    const pick = given.picks.get(part.key);
    given.picks = pick?.says === says ? without(given.picks, part.key) : new Map([...given.picks, [part.key, { own: '', ownOpen: false, ...pick, says }]]);
  };
  const ondraft = (part: Part, draft: Partial<Pick>): void => {
    const pick = given.picks.get(part.key);
    if (pick) {
      given.picks = new Map([...given.picks, [part.key, { ...pick, ...draft }]]);
    }
  };
  const onanswer = (part: Part, why: string): void => {
    const pick = given.picks.get(part.key);
    if (!pick) {
      return;
    }
    // The other containers of the same line come next.
    const question = current;
    given.current = question?.key ?? null;
    given.answers = new Map([...given.answers, [part.key, { says: pick.says, why: ownWords(why) }]]);
    given.last = part.key;
    given.picks = without(given.picks, part.key);
    const next = question?.parts.find(one => saysOf(given.answers, one) === null);
    void focusOn(next ? pickId(next) : 'noted');
  };
  const openItem = (question: Finding): void => {
    const key = itemKey(question);
    const opened = given.openItems.has(key);
    const group = question.item === null ? [question] : view.questions.filter(found =>
      found.item === question.item && found.parts.some(part => saysOf(given.answers, part) === null));
    const index = group.findIndex(found => found.key === question.key);
    if (index < shownCount(group.length, opened)) {
      return;
    }
    if (!opened) {
      given.openItems = new Set([...given.openItems, key]);
    }
  };
  const showCard = async (part: Part): Promise<void> => {
    await tick();
    const button = document.getElementById(pickId(part));
    if (!button) {
      return;
    }
    button.focus({ preventScroll: true });
    const card = button.closest('article.question');
    const inside = (node: Element | null): boolean => {
      const box = node?.getBoundingClientRect();
      return !!box && box.top >= 0 && box.left >= 0 && box.bottom <= window.innerHeight && box.right <= window.innerWidth;
    };
    if (inside(card?.querySelector('.heading') ?? null) && inside(button)) {
      return;
    }
    const first = card !== null && card === card.parentElement?.querySelector('article.question');
    goToStart(first ? document.getElementById('question') : card);
  };
  const onback = (answer: Part): void => {
    // The step keeps the page as it was before this tap, not the question that this tap puts on top.
    const before = step();
    given.answers = without(given.answers, answer.key);
    given.last = given.last === answer.key ? null : given.last;
    const question = view.questions.find(found => found.parts.includes(answer)) ?? null;
    given.current = question?.key ?? null;
    if (question) {
      openItem(question);
      if (part === 'question') {
        void showCard(answer);
      } else {
        goPart('question', () => void showCard(answer), before);
      }
    } else {
      void focusOn(pickId(answer));
    }
  };
  const focusQuestion = (question: Finding): void => {
    const part = question.parts.find(one => saysOf(given.answers, one) === null);
    if (part) {
      void focusOn(pickId(part));
    }
  };
  const onquestion = (question: Finding): void => {
    // The step that is left keeps the page before this tap: its question and its open list.
    const before = step();
    openItem(question);
    given.current = question.key;
    given.moreOpen = false;
    const first = question.parts.find(one => saysOf(given.answers, one) === null);
    goPart('question', () => {
      if (first) {
        void showCard(first);
      }
    }, before);
  };
  const ontile = (tile: Tile): void => {
    const opens = given.tile !== tile.key;
    given.tile = opens ? tile.key : null;
    void focusOn(`tile-${tile.key}`);
  };
  // From the numbers of a row to the finding that they are from.
  const onholes = (found: Finding): void => {
    given.tile = 'known_holes';
    goPart('numbers', () => void focusOn(`line-${found.key}`));
  };
  // From the box on top to what is new without a question.
  const onchanged = (): void => {
    given.tile = 'since_last_visit';
    goPart('numbers', () => void focusOn('changed'));
  };
  // From the sentence on top to the list of what we could not see.
  const onpartly = (): void => {
    goPart('numbers', () => void focusOn('blind'));
  };
  const onopen = ({ index }: Row): void => {
    given.rows = given.rows.has(index) ? new Set([...given.rows].filter(one => one !== index)) : new Set([...given.rows, index]);
  };
  const showRow = async (index: number): Promise<void> => {
    await tick();
    const row = document.getElementById(`row-${index}`);
    if (row) {
      goToRow(row, row.closest('.row')?.querySelector('.detail') ?? null);
    }
  };
  const onrow = (index: number): void => {
    given.rows = new Set([...given.rows, index]);
    goPart('map', () => void showRow(index));
  };

  $effect(() => {
    document.body.dataset.part = part;
    document.body.dataset.landed = landed ?? '';
    pageNav.set({
      server: view.server,
      at: view.at,
      part,
      open: openQuestions(given.answers, view).length,
      worth: view.worth.length,
      go: (next: Place) => goPart(next),
    });
  });
</script>

<svelte:head><title>Senn, {nameAsText(view.server)}{own ? '' : words.anExample}</title></svelte:head>

<div class="view">
<div class="server" data-part="question">
  <p class="small"><Text text={view.sentence} />{#if view.partly !== null}{' '}<button type="button" class="link" onclick={onpartly}><Text text={view.partly} /></button>{/if}</p>
</div>

<div class="columns">
  <div class="left">
    <section aria-labelledby="question" data-part="question">
      <h2 id="question" tabindex="-1">{words.question}</h2>
      {#if current}
        {#key current}
          <Cards {view} questions={asked} {own} {answersFor} {given} {onpick} {onanswer} {ondraft} {onback} {onrow} onmore={focusQuestion} />
        {/key}
      {:else}
        <div class="nothing">
          <p>{view.questions.length > 0 ? words.allAnswered : words.noQuestion}</p>
          <!-- Somebody who reads only this box must not think that nothing happened. It asks nothing, so it has no colour. -->
          {#if view.changed.length > 0}
            <button type="button" class="link" onclick={onchanged}>{view.changed.length === 1 ? words.butChanged.one : say(words.butChanged.many, { count: view.changed.length })}</button>
          {/if}
          <!-- Without a question, all would seem to be well. So the doubt about the number stands here, and not below the numbers. -->
          {#if doubt !== null}<p class="small" id="doubt-open_questions"><Text text={doubt} /></p>{/if}
        </div>
      {/if}
      <!-- It is there from the start, so that a screen reader says what comes into it. -->
      <div role="status">
        {#if last}
          <div class="noted" id="noted" tabindex="-1" transition:slide={quick()}>
            <p class="hidden" id="noted-about"><Text text={last.found?.says[0] ?? ''} /></p>
            {#if last.part.name !== null}<p class="part-name" id="noted-name"><Name name={last.part.name} appKind={last.part.appKind} /></p>{/if}
            <Said part={last.part} here={last.answer} />
            {#if last.answer.says === 'not_intended'}<p class="small">{words.goesToFix}</p>{/if}
            {#key last.part}
              <Fold title={words.holds}><Holds part={last.part} here={last.answer} /></Fold>
            {/key}
            <button type="button" class="link" aria-describedby="noted-about {last.part.name === null ? '' : 'noted-name'}" onclick={() => onback(last.part)}>{words.takeBack}</button>
          </div>
        {/if}
      </div>
      {#if waiting.length > 0}
        <MoreLines
          label={moreLabel}
          lines={given.moreOpen ? [] : waiting.map(question => question.says[0])}
          buttonClass="link more"
          expanded={given.moreOpen}
          onclick={() => { given.moreOpen = !given.moreOpen; }}
        />
        {#if given.moreOpen}
          <Waiting {view} {waiting} {own} {given} {onquestion} />
        {/if}
      {/if}
      {#if toFix.length > 0}
        <div class="fix">
          <h3>{words.toFix}</h3>
          <ul class="lines box">
            {#each toFix as { found, part } (part.key)}
              <li class="line">
                <Found {view} {found} answers={given.answers} place="fix-{part.key}" level={4} only={part} last={given.last} {onback} {onrow} />
              </li>
            {/each}
          </ul>
        </div>
      {/if}
      {#if canAnswer && !hasLine}<p class="small leaves">{own ? own.says.leaves : words.nothingLeaves}</p>{/if}
    </section>
    <Worth {view} {given} {onrow} />
    <Numbers {view} {given} {ontile} {onback} {onrow} />
    {#if own && view.unnamed.length > 0}<own.Others {view} {onrow} />{/if}
  </div>
  <ReachMap {view} {given} {onopen} {onquestion} {onholes} />
  {#if view.couldNotSee.length + view.seenInPart.length > 0}
    <section class="blind-part" aria-labelledby="blind" data-part="numbers">
      <h2 id="blind" tabindex="-1">{words.blind}</h2>
      {#if view.couldNotSee.length > 0}
        <ul class="blind">
          {#each view.couldNotSee as text, i (i)}<li><Text {text} /></li>{/each}
        </ul>
      {/if}
      {#if view.seenInPart.length > 0}
        <h3>{words.inPart}</h3>
        <ul class="blind">
          {#each view.seenInPart as text, i (i)}<li><Text {text} /></li>{/each}
        </ul>
      {/if}
    </section>
  {/if}
</div>
</div>
