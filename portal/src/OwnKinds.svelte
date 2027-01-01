<!-- The findings that no tile names, by what they are about. The findings and their kinds stand in the order of the file. -->
<script lang="ts">
  import Found from './Found.svelte';
  import { ownWords } from './own-words.ts';
  import type { View } from './read.ts';
  import { itemsOf } from './state.ts';

  interface Props {
    view: View;
    onrow: (index: number) => void;
  }
  const { view, onrow }: Props = $props();
  const kinds = $derived([...new Set(view.unnamed.map(found => found.kind))]);
  // None of them is a question, so nothing is answered here.
  const none = new Map<string, never>();
</script>

{#each kinds as kind (kind)}
  <h4 class="since-title">{ownWords.kinds[kind]}</h4>
  <ul class="lines">
    {#each itemsOf(view.unnamed.filter(found => found.kind === kind)) as item (item[0].key)}
      <li class="line">
        {#each item as found (found.key)}
          <div class="line-inside"><Found {view} {found} answers={none} place="others" level={5} {onrow} /></div>
        {/each}
      </li>
    {/each}
  </ul>
{/each}
