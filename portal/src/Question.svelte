<!-- The card that asks. -->
<script lang="ts">
  import Drawing from './Drawing.svelte';
  import { drawn } from './drawn.ts';
  import Holds from './Holds.svelte';
  import Name from './Name.svelte';
  import NotWanted from './NotWanted.svelte';
  import type { Own } from './own-parts.ts';
  import { saidBefore } from './phrases.ts';
  import type { Finding, Part, Says, View } from './read.ts';
  import Reasons from './Reasons.svelte';
  import Said from './Said.svelte';
  import Say from './Say.svelte';
  import { hasText } from './sentence.ts';
  import Sentences from './Sentences.svelte';
  import { isRatedHigh, saysOf } from './state.ts';
  import type { Pick, State } from './state.ts';
  import Text from './Text.svelte';
  import Why from './Why.svelte';
  import { say, words } from './words.ts';

  interface Props {
    view: View;
    question: Finding;
    // The one above it on the same card, when both are one item in the note.
    before: Finding | null;
    own: Own | null;
    answersFor: (part: Part) => Says[];
    given: State;
    onpick: (says: Says, part: Part) => void;
    onanswer: (part: Part, why: string) => void;
    ondraft: (part: Part, draft: Partial<Pick>) => void;
    onback: (part: Part) => void;
    onrow: (index: number) => void;
  }
  const { view, question, before, own, answersFor, given, onpick, onanswer, ondraft, onback, onrow }: Props = $props();

  const asked = $derived(before ? `asked-${question.key}` : 'asked');
  // What the one above says word for word is not said again.
  const says = $derived<Finding['says']>([question.says[0], ...question.says.slice(1).filter(one => !hasText(before?.says ?? [], one))]);
  const drawing = $derived(drawn(view, question));
  const place = $derived(question.places[0] ?? null);
  const answered = $derived(question.parts.filter(part => saysOf(given.answers, part) !== null).length);
  const firstOpen = $derived(question.parts.find(part => saysOf(given.answers, part) === null));
  // An old program in the drawing says what has changed. Then the sentence about it stands only in the part that opens.
  const saysChange = $derived(drawing === null || drawing.then === null);
  const hasInset = $derived(drawing !== null || question.whyHere !== null || question.notChecked !== null || question.earlier !== null);
  // A new tap on an answer closes the box in NotWanted, while the line itself stays.
  const picked = $derived(question.parts.map(part => `${part.key}:${given.picks.get(part.key)?.says ?? ''}`).join(' '));
</script>

<article class="question" aria-labelledby={asked}>
  {#if hasInset}
    <div class="inset">
      {#if drawing}
        <Drawing {drawing} asks={row => row.asks.some(({ question: one, part }) => one === question && saysOf(given.answers, part) === null)} onMap={place ? () => onrow(place.index) : undefined} describedBy={asked} />
      {:else if question.whyHere !== null}
        <p><Text text={question.whyHere} />{#if question.severity !== null}{' '}{say(words.rated, { severity: words.severity[question.severity] })}{/if}</p>
      {/if}
      {#if question.notChecked !== null}<p class="unchecked"><Text text={question.notChecked} /></p>{/if}
      {#if question.earlier}
        {#if saysChange}<p><b>{words.changed}.</b> <Text text={question.earlier.changed} /></p>{/if}
        <p class="note typed"><Say phrase={saidBefore(question.earlier)} /></p>
      {/if}
    </div>
  {/if}

  <Sentences {says} level={3} id={asked} />
  {#if question.severity !== null && isRatedHigh(question)}
    <p class="rated-line">{say(words.rated, { severity: words.severity[question.severity] })}</p>
  {/if}

  {#if question.parts.length > 1}<p class="ask">{words.each}{#if answered > 0}{' '}{say(words.answeredOf, { count: answered, all: question.parts.length })}{/if}</p>{/if}
  {#each question.parts as part (part.key)}
    {const here = $derived(given.answers.get(part.key))}
    {const pick = $derived(given.picks.get(part.key))}
    <div class="part" role="group" aria-labelledby={part.name === null ? asked : `name-${part.key}`}>
      {#if part.name !== null}<p class="part-name" id="name-{part.key}"><Name name={part.name} appKind={part.appKind} /></p>{/if}
      {#if saysOf(given.answers, part) !== null}
        <Said {part} {here} />
        {#if here && part.key !== given.last}
          <button type="button" class="link" aria-describedby="{asked} {part.name === null ? '' : `name-${part.key}`}" onclick={() => onback(part)}>{words.takeBack}</button>
        {/if}
      {:else}
        {#if part.later}<Said {part} />{/if}
        <div class="two">
          {#each answersFor(part) as says (says)}
            <button type="button" class="answer" id="pick-{says}-{part.key}" aria-pressed={pick?.says === says} onclick={() => onpick(says, part)}>{words.answer[says]}</button>
          {/each}
        </div>
        {#if own && answersFor(part).length === 0}<p class="small">{own.says.noLine}</p>{/if}
        {#if part === firstOpen && before === null}<p class="small nothing-changes">{answersFor(part).length === 2 ? words.changesNothing : words.noneChanges}</p>{/if}
        <!-- It is there from the start, so that a screen reader says what comes into it. -->
        <div class="ask not-yet" role="status">{#if pick && own}{own.says.typeIt}{:else if pick}{words.notYet}{#if pick.says !== 'not_true' && (question.reasons?.[pick.says] ?? []).length > 0}{' '}{words.oneTap}{/if}{/if}</div>
        {#if pick && own}
          <own.Line line={own.lineOf(part, pick.says) ?? ''} />
          <p class="small next-look"><Text text={own.says.countsLater} /></p>
          <Holds {part} here={pick} />
        {:else if pick}
          <Reasons {question} {part} {pick} {onanswer} {ondraft} />
        {/if}
      {/if}
    </div>
  {/each}

  {#if answered < question.parts.length}
    {#key picked}<NotWanted {question} />{/key}
  {/if}

  <Why found={question} answers={given.answers} isAsked todo={false} above={saysChange ? 'both' : 'said'} noRated={isRatedHigh(question)}>
    <p class="foot">
      <span><span class="small">{words.itsNumber}</span> <code>{question.shownId}</code></span>
      {#if question.since !== null && view.compared}<span class="small">{words.compared[view.compared.kind][question.since]}</span>{/if}
      {#if question.places[0]}
        {const { index } = $derived(question.places[0])}
        <button type="button" class="link" aria-describedby={asked} onclick={() => onrow(index)}>{words.onMap}</button>
      {/if}
    </p>
  </Why>
</article>
