<!-- The cards of the current item: three at first, and the rest behind a line. -->
<script lang="ts">
  import { tick } from 'svelte';
  import MoreLines from './MoreLines.svelte';
  import Question from './Question.svelte';
  import type { Own } from './own-parts.ts';
  import type { Finding, Part, Says, View } from './read.ts';
  import { hiddenCount, isRatedCritical, isRatedHigh, itemKey, moreKind, shownCount } from './state.ts';
  import type { Pick, State } from './state.ts';

  interface Props {
    view: View;
    questions: Finding[];
    own: Own | null;
    answersFor: (part: Part) => Says[];
    given: State;
    onpick: (says: Says, part: Part) => void;
    onanswer: (part: Part, why: string) => void;
    ondraft: (part: Part, draft: Partial<Pick>) => void;
    onback: (part: Part) => void;
    onrow: (index: number) => void;
    onmore: (question: Finding) => void;
  }
  const { view, questions, own, answersFor, given, onpick, onanswer, ondraft, onback, onrow, onmore }: Props = $props();

  const key = $derived(questions[0] ? itemKey(questions[0]) : '');
  const opened = $derived(given.openItems.has(key));
  const shown = $derived(questions.slice(0, shownCount(questions.length, opened)));
  const hidden = $derived(hiddenCount(questions.length, opened));
  const hiddenCritical = $derived(hidden > 0 ? questions.slice(3).filter(isRatedCritical).length : 0);
  const hiddenHigh = $derived(hidden > 0 ? questions.slice(3).filter(isRatedHigh).length : 0);

  const reveal = async (): Promise<void> => {
    given.openItems = new Set([...given.openItems, key]);
    await tick();
    const firstNew = questions[3];
    if (firstNew) {
      onmore(firstNew);
    }
  };
</script>

{#each shown as question, i (question.key)}
  <Question {view} {question} before={shown[i - 1] ?? null} {own} {answersFor} {given} {onpick} {onanswer} {ondraft} {onback} {onrow} />
{/each}
{#if hidden > 0}
  <MoreLines label={moreKind(hidden, hiddenCritical, hiddenHigh)} lines={questions.slice(3).map(question => question.says[0])} buttonClass="link cards-more" onclick={reveal} />
{/if}
