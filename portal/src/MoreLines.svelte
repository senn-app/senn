<!-- A line that opens what more is behind it. On paper it prints the first sentence of each line behind it, with the button
     and the first sentence in one box that no page break splits. -->
<script lang="ts">
  import type { Sentence } from './sentence.ts';
  import Text from './Text.svelte';

  interface Props {
    label: string;
    lines?: readonly Sentence[];
    buttonClass?: string;
    expanded?: boolean;
    onclick: () => void;
  }
  const { label, lines = [], buttonClass = 'link', expanded, onclick }: Props = $props();
</script>

<div class="more-block">
  <div class="more-piece">
    <button type="button" class={buttonClass} aria-expanded={expanded} onclick={onclick}>{label}</button>
    {#if lines[0]}<p class="more-line more-first"><Text text={lines[0]} /></p>{/if}
  </div>
  {#if lines.length > 1}
    <div class="more-rest">
      {#each lines.slice(1) as line, i (i)}<p class="more-line"><Text text={line} /></p>{/each}
    </div>
  {/if}
</div>
