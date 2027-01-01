<!-- The page for one data file. Nothing here sends anything. -->
<script lang="ts">
  import { tick } from 'svelte';
  import { slide } from 'svelte/transition';
  import Fold from './Fold.svelte';
  import Found from './Found.svelte';
  import Holds from './Holds.svelte';
  import { goTo, quick } from './motion.ts';
  import type { Own } from './own-parts.ts';
  import Numbers from './Numbers.svelte';
  import Name from './Name.svelte';
  import { nameAsText, when } from './phrases.ts';
  import Question from './Question.svelte';
  import ReachMap from './ReachMap.svelte';
  import type { Finding, Part, Row, Says, Tile, View } from './read.ts';
  import Said from './Said.svelte';
  import { ownWords } from './signs.ts';
  import { currentQuestion, openQuestions, saysOf, start } from './state.ts';
  import type { Pick } from './state.ts';
  import Text from './Text.svelte';
  import Waiting from './Waiting.svelte';
  import { say, words } from './words.ts';

  interface Props {
    view: View;
    // null means: this is the example.
    own: Own | null;
  }
  const { view, own }: Props = $props();

  let given = $state(start());
  const open = $derived(openQuestions(given.answers, view));
  const current = $derived(currentQuestion(open, given.current));
  // What is one item in the note is one card.
  const asked = $derived(open.filter(question => question === current || (question.item !== null && question.item === current?.item)));
  // The card itself says then that nothing is sent.
  const hasLine = $derived(own !== null && asked.some(question => question.parts.some(part => given.picks.has(part.key))));
  const waiting = $derived(open.filter(question => !asked.includes(question)));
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
  const onback = (part: Part): void => {
    given.answers = without(given.answers, part.key);
    given.last = given.last === part.key ? null : given.last;
    given.current = view.questions.find(question => question.parts.includes(part))?.key ?? null;
    void focusOn(pickId(part));
  };
  const onquestion = (question: Finding): void => {
    given.current = question.key;
    given.moreOpen = false;
    const part = question.parts.find(one => saysOf(given.answers, one) === null);
    if (part) {
      void focusOn(pickId(part)).then(() => document.getElementById('question')?.scrollIntoView({ block: 'nearest' }));
    }
  };
  const ontile = (tile: Tile): void => {
    const opens = given.tile !== tile.key;
    given.tile = opens ? tile.key : null;
    void focusOn(`tile-${tile.key}`);
  };
  // From the numbers of a row to the finding that they are from.
  const onholes = (found: Finding): void => {
    given.tile = 'known_holes';
    void focusOn(`line-${found.key}`);
  };
  // From the box on top to what is new without a question.
  const onchanged = (): void => {
    given.tile = 'since_last_visit';
    void focusOn('changed');
  };
  const onopen = ({ index }: Row): void => {
    given.rows = given.rows.has(index) ? new Set([...given.rows].filter(one => one !== index)) : new Set([...given.rows, index]);
  };
  const onrow = (index: number): void => {
    given.rows = new Set([...given.rows, index]);
    void focusOn(`row-${index}`);
  };
</script>

<svelte:head><title>Senn: {nameAsText(view.server)}{own ? '' : words.anExample}</title></svelte:head>

<header class="server">
  <h1><Name name={view.server} /></h1>
  <p class="small"><span>{say(words.looked, { when: when(view.at) })}</span>{' '}<span><Text text={view.sentence} /></span>{#if view.partly !== null}{' '}<span><Text text={view.partly} /></span>{/if}</p>
</header>

<div class="columns">
  <div class="left">
    <section aria-labelledby="question">
      <h2 id="question">{words.question}</h2>
      {#if current}
        {#key current}
          {#each asked as question, i (question.key)}
            <Question {view} {question} before={asked[i - 1] ?? null} {own} {answersFor} {given} {onpick} {onanswer} {ondraft} {onback} {onrow} />
          {/each}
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
        <button type="button" class="link more" aria-expanded={given.moreOpen} onclick={() => { given.moreOpen = !given.moreOpen; }}>
          {waiting.length === 1 ? words.more.one : say(words.more.many, { count: waiting.length })}
        </button>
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
    <Numbers {view} {given} {ontile} {onback} {onrow} />
    {#if own && view.unnamed.length > 0}<own.Others {view} {onrow} />{/if}
  </div>
  <ReachMap {view} {given} {onopen} {onquestion} {onholes} />
  {#if view.couldNotSee.length + view.seenInPart.length > 0}
    <section class="blind-part" aria-labelledby="blind">
      <h2 id="blind">{words.blind}</h2>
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
