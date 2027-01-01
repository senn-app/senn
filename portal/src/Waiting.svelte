<!-- The questions that wait. What is one item in the note stands in one line and opens as one card. -->
<script lang="ts">
  import { slide } from 'svelte/transition';
  import Found from './Found.svelte';
  import { quick } from './motion.ts';
  import type { Own } from './own-parts.ts';
  import type { Finding, View } from './read.ts';
  import { itemsOf, sharedBy } from './state.ts';
  import type { State } from './state.ts';
  import Text from './Text.svelte';
  import { words } from './words.ts';

  interface Props {
    view: View;
    waiting: Finding[];
    own: Own | null;
    given: State;
    onquestion: (question: Finding) => void;
  }
  const { view, waiting, own, given, onquestion }: Props = $props();
</script>

<ol class="lines box waiting" transition:slide={quick()}>
  {#each itemsOf(waiting) as item (item[0].key)}
    {const says = $derived(sharedBy(item)?.says ?? [])}
    <li class="line">
      {#each item as question (question.key)}
        <div class="line-inside">
          <Found {view} found={question} answers={given.answers} place="waiting" level={3} short shared={{ says, todo: null }} />
          {#if question.parts.some(part => given.picks.has(part.key))}<p class="small">{own ? own.says.tapped : words.notYetThere}</p>{/if}
        </div>
      {/each}
      {#if says.length > 0}<p><b>{words.forEach}</b>{#each says as sentence, i (i)}{' '}<span><Text text={sentence} /></span>{/each}</p>{/if}
      <button type="button" class="link" aria-describedby={item.map(question => `waiting-${question.key}`).join(' ')} onclick={() => onquestion(item[0])}>{words.showQuestion}</button>
    </li>
  {/each}
</ol>
