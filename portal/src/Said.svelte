<!-- What was answered: here on the page, or in the file. There it can be from before the visit, from after it, or both. -->
<script lang="ts">
  import { saidHere, saidThen, tookBack } from './phrases.ts';
  import type { Part } from './read.ts';
  import Say from './Say.svelte';
  import type { Given } from './state.ts';
  import { words } from './words.ts';

  interface Props {
    part: Pick<Part, 'answer'> & Partial<Pick<Part, 'later'>>;
    here?: Given | undefined;
  }
  const { part, here }: Props = $props();
  const later = $derived(part.later ?? null);
</script>

{#if here}
  <p class="said typed"><Say phrase={saidHere(here)} /></p>
{:else}
  {#if part.answer}<p class="said typed"><Say phrase={saidThen(part.answer)} /></p>{/if}
  {#if later?.answer}
    <p class="said typed"><Say phrase={saidThen(later.answer)} />{' '}{words.countsLater}</p>
  {:else if later}
    <p class="said"><Say phrase={tookBack(later)} /></p>
  {/if}
{/if}
