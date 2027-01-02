<!-- The part of a finding that opens. It is the same wherever a finding stands, and holds all that the file says about it
     and that does not stand above it already. Its title says whether something was not read. -->
<script lang="ts">
  import type { Snippet } from 'svelte';
  import Fold from './Fold.svelte';
  import Holds from './Holds.svelte';
  import Name from './Name.svelte';
  import { saidBefore } from './phrases.ts';
  import Reach from './Reach.svelte';
  import type { Finding } from './read.ts';
  import type { Sentence } from './sentence.ts';
  import Say from './Say.svelte';
  import { wasAnswered } from './state.ts';
  import type { Answers } from './state.ts';
  import Text from './Text.svelte';
  import { phrase, say, words } from './words.ts';

  interface Props {
    found: Finding;
    answers: Answers;
    // Whether it is a question, also one that has its answer.
    isAsked: boolean;
    // Whether "What to do" stands in here. Otherwise it stands above.
    todo: boolean;
    // What stands above it already about an earlier answer: only what was said, or also what has changed since.
    above?: 'said' | 'both' | null;
    // Sentences that stand only when this part opens, after the first one.
    rest?: Sentence[];
    // Whether the card above already says the rating.
    noRated?: boolean;
    children?: Snippet;
  }
  const { found, answers, isAsked, todo, above = null, rest = [], noRated = false, children }: Props = $props();

  const earlier = $derived(found.earlier && (above !== 'both' || found.earlier.covers !== null || found.earlier.until !== null) ? found.earlier : null);
  const title = $derived((found.reach?.notRead.length ?? 0) > 0 ? words.fold.unread : words.fold.why);
  // What an answer would be for says nothing where nobody can answer.
  const isAnswerable = $derived(isAsked || found.parts.some(part => wasAnswered(answers, part)));
  const parts = $derived(!isAnswerable ? [] : found.parts.filter(part => [part.name, part.covers, part.until, part.answer?.covers ?? null, part.answer?.until ?? null, part.later?.answer?.covers ?? null, part.later?.answer?.until ?? null].some(one => one !== null)));
  const rated = $derived(noRated || found.severity === null ? null : say(words.rated, { severity: words.severity[found.severity] }));
  const isEmpty = $derived(rest.length === 0 && !earlier && found.whyHere === null && rated === null && !found.reach && found.places.length === 0 && parts.length === 0 && !(todo && found.todo !== null));
</script>

{#if isEmpty}
  {@render children?.()}
{:else}
  <Fold {title}>
    {#if rest.length > 0}
      <div class="rest">{#each rest as sentence, i (i)}<p><Text text={sentence} /></p>{/each}</div>
    {/if}
    <dl class="facts">
      {#if earlier}
        <div>
          <dt>{above === 'both' ? words.answerBefore : words.changed}</dt>
          {#if above !== 'both'}<dd><Text text={earlier.changed} /></dd>{/if}
          {#if above === null}<dd class="typed"><Say phrase={saidBefore(earlier)} /></dd>{/if}
          {#if earlier.covers !== null}<dd><Say phrase={phrase(words.coversThen, { covers: earlier.covers })} /></dd>{/if}
          {#if earlier.until !== null}<dd><Say phrase={phrase(words.untilThen, { until: earlier.until })} /></dd>{/if}
        </div>
      {/if}
      {#if found.whyHere !== null || rated !== null}
        <div><dt>{words.whyHere}</dt><dd>{#if found.whyHere !== null}<Text text={found.whyHere} />{' '}{/if}{rated}</dd></div>
      {/if}
      {#if found.reach}<Reach restsOn={found.reach.restsOn} notRead={found.reach.notRead} />{/if}
      {#if todo && found.todo !== null}<div><dt>{words.todo}</dt><dd><Text text={found.todo} /></dd></div>{/if}
      {#if found.places.length > 0}
        <div><dt>{words.places}</dt><dd>{#each found.places as { index, what, appKind, port }, i (index)}{i > 0 ? ', ' : ''}{#if port}{say(words.portAnd, port)}{:else}<Name name={what} {appKind} />{/if}{/each}</dd></div>
      {/if}
      {#each parts as part (part.key)}
        <div>
          <dt>{#if part.name === null}{words.yourAnswer}{:else}<Name name={part.name} appKind={part.appKind} />{#if found.parts.length > 1}{' '}<code>{part.shownId}</code>{/if}{/if}</dt>
          <dd><Holds {part} here={answers.get(part.key)} /></dd>
        </div>
      {/each}
    </dl>
    {@render children?.()}
  </Fold>
{/if}
