<!-- What is worth doing and asks nothing: what the crew may do, and what has something to do and stands behind no number. No turquoise: Senn asks nothing here. -->
<script lang="ts">
  import { tick } from 'svelte';
  import { goTo } from './motion.ts';
  import MoreLines from './MoreLines.svelte';
  import type { State } from './state.ts';
  import type { Finding, View } from './read.ts';
  import { hiddenCount, isRatedCritical, isRatedHigh, itemKey, itemsOf, moreKind, shownCount } from './state.ts';
  import Text from './Text.svelte';
  import Why from './Why.svelte';
  import { say, words } from './words.ts';

  interface Props {
    view: View;
    given: State;
    onrow: (index: number) => void;
  }
  const { view, given, onrow }: Props = $props();
  const worth = $derived(view.worth);
  const keyOf = (item: readonly Finding[]): string => item[0] ? itemKey(item[0]) : '';
  const opened = (item: readonly Finding[]): boolean => given.openItems.has(keyOf(item));

  const shownOf = (item: readonly Finding[]): readonly Finding[] => item.slice(0, shownCount(item.length, opened(item)));
  const hiddenOf = (item: readonly Finding[]): number => hiddenCount(item.length, opened(item));
  const reveal = async (item: readonly Finding[]): Promise<void> => {
    const key = keyOf(item);
    if (key === '') {
      return;
    }
    given.openItems = new Set([...given.openItems, key]);
    await tick();
    const firstNew = item[3];
    if (firstNew) {
      goTo(`worth-${firstNew.key}`);
    }
  };
</script>

{#snippet one(found: Finding)}
  <div class="line-inside" id="worth-{found.key}" tabindex="-1">
    <div class="says">
      <h3 class="heading" id="worth-{found.key}-heading"><Text text={found.says[0]} /></h3>
    </div>
    {#if found.severity !== null && isRatedHigh(found)}
      <p class="rated-line">{say(words.rated, { severity: words.severity[found.severity] })}</p>
    {/if}
    {#if found.notChecked !== null}<p class="unchecked"><Text text={found.notChecked} /></p>{/if}
    {#if found.todo !== null}<p class="todo"><b>{words.todo}:</b> <Text text={found.todo} /></p>{/if}
    <Why found={found} answers={given.answers} isAsked={false} todo={false} rest={found.says.slice(1)} noRated={isRatedHigh(found)}>
      <p class="foot">
        <span><span class="small">{words.itsNumber}</span> <code>{found.shownId}</code></span>
        {#if found.places[0]}
          {const { index } = $derived(found.places[0])}
          <button type="button" class="link" aria-describedby="worth-{found.key}-heading" onclick={() => onrow(index)}>{words.onMap}</button>
        {/if}
      </p>
    </Why>
  </div>
{/snippet}

{#if worth.length > 0}
  <section class="worth" aria-labelledby="worth" data-part="worth">
    <h2 id="worth" tabindex="-1">{words.worth}</h2>
    <p class="small">{words.worthNote}</p>
    <ul class="lines">
      {#each itemsOf(worth) as item (item[0].key)}
        {const shown = $derived(shownOf(item))}
        {const hidden = $derived(hiddenOf(item))}
        {const critical = $derived(hidden > 0 ? item.slice(3).filter(isRatedCritical).length : 0)}
        {const high = $derived(hidden > 0 ? item.slice(3).filter(isRatedHigh).length : 0)}
        <li class="line">
          {#each shown as found (found.key)}{@render one(found)}{/each}
          {#if hidden > 0}
            <MoreLines label={moreKind(hidden, critical, high)} lines={item.slice(3).map(found => found.says[0])} buttonClass="link worth-more" onclick={() => void reveal(item)} />
          {/if}
        </li>
      {/each}
    </ul>
  </section>
{/if}
