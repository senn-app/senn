<!-- The question as a piece of the map: where from, the port, and the program behind it. -->
<script lang="ts">
  import type { Drawn } from './drawn.ts';
  import Name from './Name.svelte';
  import type { Row } from './read.ts';
  import Text from './Text.svelte';
  import Thing from './Thing.svelte';
  import { words } from './words.ts';

  interface Props {
    drawing: Drawn;
    // Whether the question still asks about this row.
    asks: (row: Row) => boolean;
    // Where to go when the drawing is tapped, when the question has a place on the map.
    onMap?: (() => void) | undefined;
    // The heading of the question, so that a screen reader says which question the button is about.
    describedBy?: string | undefined;
  }
  const { drawing, asks, onMap, describedBy }: Props = $props();
  const only = $derived(drawing.rows.length === 1 && drawing.rows[0]?.port ? drawing.rows[0] : null);
</script>

{#snippet leads()}<span class="wire"><span class="hidden">{' '}{words.leadsTo}{' '}</span></span>{/snippet}
{#snippet port(row: Row)}
  <span class="name"><Thing name={row.what} appKind={row.appKind} port={row.port} /></span>
{/snippet}
{#snippet program(row: Row)}
  <span class={['name', 'now', { hot: asks(row), none: row.leadsTo.length === 0 }]}>{#each row.leadsTo.slice(0, 1) as to (to.id)}<Thing name={to.name} appKind={to.appKind} port={to.port} />{:else}{words.missing[row.missing ?? 'program']}{/each}</span>
{/snippet}

<div class="drawing">
  {#if only}
    <div class={['piece', { long: drawing.isLong }]}>
      <span class="from"><Text text={drawing.from} /></span>
      {@render leads()}
      {@render port(only)}
      {@render leads()}
      {@render program(only)}
      {#if drawing.then !== null}
        <span class="was"></span>
        <span class="name then"><span class="hidden">{words.before}{' '}</span><s><Name name={drawing.then.name} appKind={drawing.then.appKind} /></s></span>
      {/if}
    </div>
  {:else}
    <div class={['piece-many', { long: drawing.isLong }]}>
      <span class="from"><Text text={drawing.from} /><span class="hidden">{' '}{words.leadsTo}</span></span>
      <ul>
        {#each drawing.rows as row (row.index)}
          <li>
            {#if row.leadsTo.length > 0 || row.missing !== null}
              {@render port(row)}
              {@render leads()}
              {@render program(row)}
            {:else}
              <span class={['name', { hot: asks(row) }]}><Name name={row.what} appKind={row.appKind} /></span>
            {/if}
          </li>
        {/each}
      </ul>
    </div>
  {/if}
  {#if onMap}
    <button type="button" class="drawing-map" aria-label={words.onMap} aria-describedby={describedBy} onclick={onMap}></button>
  {/if}
</div>
{#each drawing.doubts as text, i (i)}<p class="doubt"><Text {text} /></p>{/each}
