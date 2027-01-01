<!-- What a place rests on, and what was not read for it. -->
<script lang="ts">
  import type { Sentence } from './sentence.ts';
  import Text from './Text.svelte';
  import { words } from './words.ts';

  interface Props {
    restsOn: Sentence[];
    notRead: Sentence[];
  }
  const { restsOn, notRead }: Props = $props();
</script>

{#snippet fact(title: string, texts: Sentence[])}
  {#if texts.length > 0}
    <div><dt>{title}</dt><dd>{#each texts as text, i (i)}<span><Text {text} /></span>{' '}{/each}</dd></div>
  {/if}
{/snippet}

{@render fact(words.restsOn, restsOn)}
{@render fact(words.notRead, notRead)}
