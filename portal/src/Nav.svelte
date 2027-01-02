<!-- The line on top with the server and the parts, and on the phone the bar at the bottom. -->
<script lang="ts">
  import { pageNav } from './nav.ts';
  import type { Part } from './nav.ts';
  import Name from './Name.svelte';
  import { when } from './phrases.ts';
  import { say, words } from './words.ts';

  interface Entry {
    id: Part;
    label: string;
    count: number | null;
    asks: boolean;
  }
  const items = $derived.by((): Entry[] => {
    const state = $pageNav;
    if (!state) {
      return [];
    }
    const all: Entry[] = [
      { id: 'question', label: words.parts.question, count: state.open > 0 ? state.open : null, asks: true },
    ];
    if (state.worth > 0) {
      all.push({ id: 'worth', label: words.parts.worth, count: state.worth > 0 ? state.worth : null, asks: false });
    }
    all.push({ id: 'map', label: words.parts.map, count: null, asks: false }, { id: 'numbers', label: words.parts.numbers, count: null, asks: false });
    return all;
  });
  const choose = (event: MouseEvent, next: Part): void => {
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) {
      return;
    }
    event.preventDefault();
    $pageNav?.go(next);
  };
</script>

{#snippet sign(part: Part)}
  {#if part === 'question'}
    <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3.5" y="3.5" width="17" height="17" rx="2.5"/><path d="M9.6 9.7a2.45 2.45 0 1 1 3.5 2.2c-.8.4-1.1.9-1.1 1.7M12 16.4v.1"/></svg>
  {:else if part === 'worth'}
    <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 7l1.6 1.6L8.5 5.7M4 16l1.6 1.6L8.5 14.7M12.5 7.5h7.5M12.5 16.5h7.5"/></svg>
  {:else if part === 'map'}
    <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M10 3.5h10.5v17H10M3.5 8h9M3.5 16h9M10 3.5v2M10 10.5v3M10 18.5v2"/></svg>
  {:else}
    <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3.5" y="4" width="7.2" height="7" rx="1.3"/><rect x="13.3" y="4" width="7.2" height="7" rx="1.3"/><rect x="3.5" y="13.5" width="17" height="6.5" rx="1.3"/></svg>
  {/if}
{/snippet}

{#if $pageNav}
  <header class="line-top">
    <div class="line-top-in">
      <div class="line-top-row">
        <h1><Name name={$pageNav.server} /></h1>
        <span class="when">{when($pageNav.at)}</span>
        <nav class="links" aria-label={words.partsNav}>
          {#each items as entry (entry.id)}
            <a href="#{entry.id}" aria-label={entry.asks && entry.count !== null ? say(words.navQuestions, { count: entry.count }) : undefined} onclick={event => choose(event, entry.id)}>{entry.label}{#if entry.count !== null}{' '}<span class={['n', { asks: entry.asks }]} aria-hidden={entry.asks ? 'true' : undefined}>{entry.count}</span>{/if}</a>
          {/each}
        </nav>
      </div>
    </div>
  </header>
  <div class="bar-bound">
    <nav class="bottom-bar" aria-label={words.partsNav}>
      {#each items as entry (entry.id)}
        <a href="#{entry.id}" aria-current={$pageNav.part === entry.id ? 'location' : undefined} aria-label={entry.asks && entry.count !== null ? say(words.navQuestions, { count: entry.count }) : undefined} onclick={event => choose(event, entry.id)}>
          <span class="bar-word">{entry.label}</span>
          <span class="bar-sign">{@render sign(entry.id)}{#if entry.count !== null}{' '}<span class={['n', { asks: entry.asks }]} aria-hidden={entry.asks ? 'true' : undefined}>{entry.count}</span>{/if}</span>
        </a>
      {/each}
    </nav>
  </div>
{/if}
