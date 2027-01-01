<!-- The sentences of a finding, as the file has them: all of them, in their order. The first is the heading. -->
<script lang="ts">
  import type { Sentences } from './read.ts';
  import Text from './Text.svelte';

  interface Props {
    says: Sentences;
    level: 3 | 4 | 5;
    id?: string;
  }
  const { says, level, id }: Props = $props();
  const [heading, rest] = $derived([says[0], says.slice(1)]);
</script>

<div class="says">
  <svelte:element this={`h${level}`} {id} class="heading"><Text text={heading} /></svelte:element>
  {#if rest.length > 0}
    <p>{#each rest as sentence, i (i)}<span><Text text={sentence} /></span>{' '}{/each}</p>
  {/if}
</div>
