<!-- A sentence of the page with something filled in. What is not the page's own stands in an element of its own: a name in a
     box, and what an answer is for in a paragraph with a line beside it. -->
<script lang="ts">
  import Named from './Named.svelte';
  import Text from './Text.svelte';
  import { asText, signsBefore, signsBehind } from './sentence.ts';
  import { pieces } from './words.ts';
  import type { Phrase } from './words.ts';

  interface Props {
    phrase: Phrase;
  }
  const { phrase }: Props = $props();
  const all = $derived(pieces(phrase));
  // Without the signs that stand at a name already.
  const wordsAt = (words: string, i: number): string =>
    words.slice(all[i - 1]?.slot === 'name' ? signsBehind(words).length : 0, words.length - (all[i + 1]?.slot === 'name' ? signsBefore(words).length : 0));
</script>

{#each all as { text, slot }, i (i)}{#if slot === 'name'}<Named name={asText(text)} before={signsBefore(all[i - 1]?.text)} behind={signsBehind(all[i + 1]?.text)} />{:else if slot === 'covers' || slot === 'until'}<bdi class="held"><Text {text} /></bdi>{:else if slot !== null}<bdi><Text {text} /></bdi>{:else}{wordsAt(asText(text), i)}{/if}{/each}
