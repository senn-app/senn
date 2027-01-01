<!-- Ports and sites that raise no question, and are new or have another program behind them. They are no findings, so each is one
     sentence and the way to its row. The box on top leads here. -->
<script lang="ts">
  import type { Changed } from './read.ts';
  import Text from './Text.svelte';
  import { words } from './words.ts';

  interface Props {
    changed: Changed[];
    onrow: (index: number) => void;
  }
  const { changed, onrow }: Props = $props();
</script>

<div class="changed" id="changed" role="group" aria-labelledby="changed-title" tabindex="-1">
  <h4 class="since-title" id="changed-title">{words.changedTitle}</h4>
  <ul class="lines">
    {#each changed as { says, places }, i (i)}
      <li class="line">
        <p id="changed-{i}"><Text text={says} /></p>
        {#if places[0]}
          {const { index } = $derived(places[0])}
          <button type="button" class="link" aria-describedby="changed-{i}" onclick={() => onrow(index)}>{words.onMap}</button>
        {/if}
      </li>
    {/each}
  </ul>
</div>
