<!-- A finding, wherever it stands outside the card that asks: behind a tile, in a row of the map, under "Yours to fix", and in
     the list of what waits. A doubt about it stands in every one of them. -->
<script lang="ts">
  import type { Snippet } from 'svelte';
  import Name from './Name.svelte';
  import type { Finding, Part, View } from './read.ts';
  import Said from './Said.svelte';
  import Sentences from './Sentences.svelte';
  import { hasText } from './sentence.ts';
  import { wasAnswered } from './state.ts';
  import type { Answers, Shared } from './state.ts';
  import Text from './Text.svelte';
  import Why from './Why.svelte';
  import { words } from './words.ts';

  interface Props {
    view: View;
    found: Finding;
    answers: Answers;
    // Where it stands. One finding can be on the page several times, and an id stands there once.
    place: string;
    level: 3 | 4 | 5;
    // Only what it says, the doubt and the answers. The rest is where it can be opened.
    short?: boolean;
    // What the list says at its head for all of its findings, and so not here again.
    shared?: Shared | null;
    // One container among several, when it stands here for that one.
    only?: Part;
    // The answer that can be taken back somewhere else already.
    last?: string | null;
    onback?: (part: Part) => void;
    onrow?: (index: number) => void;
    children?: Snippet;
  }
  const { view, found, answers, place, level, short = false, shared = null, only, last = null, onback, onrow, children }: Props = $props();

  const [heading, ...rest] = $derived(found.says);
  const says = $derived<Finding['says']>([heading, ...rest.filter(sentence => !hasText(shared?.says ?? [], sentence))]);
  const about = $derived(`${place}-${found.key}`);
  const answered = $derived((only ? [only] : found.parts).filter(part => wasAnswered(answers, part)));
</script>

<Sentences {says} {level} id={about} />
{#if found.notChecked !== null}<p class="unchecked"><Text text={found.notChecked} /></p>{/if}
{#each answered as part (part.key)}
  {const here = $derived(answers.get(part.key))}
  <div>
    {#if part.name !== null}<p class="part-name" id="{place}-name-{part.key}"><Name name={part.name} appKind={part.appKind} /></p>{/if}
    <Said {part} {here} />
    {#if here && onback && part.key !== last}
      <button type="button" class="link" aria-describedby="{about} {part.name === null ? '' : `${place}-name-${part.key}`}" onclick={() => onback(part)}>{words.takeBack}</button>
    {/if}
  </div>
{/each}
{#if !short}
  {#if found.todo !== null && (shared?.todo ?? null) === null}<p class="todo"><b>{words.todo}:</b> <Text text={found.todo} /></p>{/if}
  <Why {found} {answers} isAsked={view.questions.includes(found)} todo={false} />
  <p class="foot">
    <span><span class="small">{words.itsNumber}</span> <code>{found.shownId}</code></span>
    {#if found.since !== null && view.compared}<span class="small">{words.compared[view.compared.kind][found.since]}</span>{/if}
    {#if onrow && found.places[0]}
      {const { index } = $derived(found.places[0])}
      <button type="button" class="link" aria-describedby={about} onclick={() => onrow(index)}>{words.onMap}</button>
    {/if}
  </p>
{/if}
{@render children?.()}
