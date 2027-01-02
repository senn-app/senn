<!-- The five tiles, and what is behind the one that is open. -->
<script lang="ts">
  import { slide } from 'svelte/transition';
  import Changes from './Changes.svelte';
  import Found from './Found.svelte';
  import { quick } from './motion.ts';
  import { when } from './phrases.ts';
  import type { Finding, Part, Tile, View } from './read.ts';
  import type { Sentence } from './sentence.ts';
  import { itemsOf, linesOf, openQuestions, sharedBy, uncheckedOf } from './state.ts';
  import type { Shared, State } from './state.ts';
  import Text from './Text.svelte';
  import { say, words } from './words.ts';

  interface Props {
    view: View;
    given: State;
    ontile: (tile: Tile) => void;
    onback: (part: Part) => void;
    onrow: (index: number) => void;
  }
  const { view, given, ontile, onback, onrow }: Props = $props();

  // Where each stands on the page: three short ones in a row, and below them two that need the width.
  const short = ['open_questions', 'answered', 'could_not_see'] as const;
  const wide = ['known_holes', 'since_last_visit'] as const;
  const tiles = $derived([...short, ...wide].flatMap(key => view.tiles.find(tile => tile.key === key) ?? []));
  const isWide = (tile: Tile): boolean => wide.some(key => key === tile.key);

  const isAllAnswered = $derived(openQuestions(given.answers, view).length === 0);
  const openTile = $derived(view.tiles.find(tile => tile.key === given.tile));
  const countOf = (tile: Tile): number => tile.key === 'could_not_see' ? tile.count : linesOf(tile, given.answers, view).length;
  const notAllSeen = $derived(view.seenInPart.length === 0 ? words.notAllSeen.none : view.couldNotSee.length === 0 ? words.notAllSeen.part : words.notAllSeen.both);
  const titleOf = ({ key }: Tile): string => {
    if (key === 'since_last_visit') {
      return view.compared ? words.compared[view.compared.kind].title : words.newOrGone;
    }
    return key === 'could_not_see' ? notAllSeen : words.tiles[key];
  };
  // Why not everything that a tile counts was looked at. Where the file says nothing about it, a row of the map can still show it.
  const blindOf = (tile: Tile): Sentence | null => tile.blind ?? (tile.key === 'known_holes' && view.isHolesUnsure ? words.imagesNotChecked : null);
  // A 0 on a server without containers would read as if everything on it had been looked into.
  const isWithoutImages = (tile: Tile): boolean => tile.key === 'known_holes' && number(tile) === '0' && blindOf(tile) === null && !view.rows.some(row => row.hasContainer);
  // The numbers are the file's. After an answer here, "Open questions" and "Answered" count what they show. Where the file has none,
  // nobody looked, and no answer makes a number of that.
  const number = (tile: Tile): string => {
    if (tile.key === 'since_last_visit') {
      return view.compared === null || tile.new === null || tile.gone === null ? words.notKnown : say(words.since, { new: tile.new, gone: tile.gone });
    }
    return tile.count === null ? words.notKnown : String(countOf(tile));
  };
  // Each has a title only when both have something in them. Otherwise the title of the tile says it.
  const seen = $derived([[words.notSeen, view.couldNotSee], [words.inPart, view.seenInPart]] as const);
  // New ones and gone ones stand under their titles. The others come first and have none: each says itself that it was not checked.
  const sinceParts = [[null, null], ['new', words.sinceParts.new], ['gone', words.sinceParts.gone]] as const;
</script>

{#snippet about(found: Finding, level: 4 | 5, shared: Shared | null)}<Found {view} {found} answers={given.answers} place="tile" {level} {shared} {onback} {onrow} />{/snippet}
{#snippet line([found, ...more]: readonly [Finding, ...Finding[]], level: 4 | 5, shared: Shared | null)}
  <li class="line" id="line-{found.key}" tabindex="-1">
    {@render about(found, level, shared)}
    {#each more as one (one.key)}<div class="line-inside" id="line-{one.key}" tabindex="-1">{@render about(one, level, shared)}</div>{/each}
  </li>
{/snippet}
{#snippet atHead(shared: Shared | null)}
  {#if shared}
    <div class="shared">
      <p><b>{words.forEach}</b>{#each shared.says as sentence, i (i)}{' '}<span><Text text={sentence} /></span>{/each}</p>
      {#if shared.todo !== null}<p><b>{words.todo}:</b> <Text text={shared.todo} /></p>{/if}
    </div>
  {/if}
{/snippet}

<section aria-labelledby="numbers" data-part="numbers">
  <div class="numbers-head">
    <h2 id="numbers" tabindex="-1">{words.numbers}</h2>
    <div class="tiles">
      {#each tiles as tile (tile.key)}
        {const doubt = $derived(isWide(tile) ? null : blindOf(tile))}
        <button type="button" class={['tile', { wide: isWide(tile) }]} id="tile-{tile.key}" aria-expanded={tile === openTile} aria-describedby={doubt === null ? undefined : `doubt-${tile.key}`} onclick={() => ontile(tile)}>
          <span class="label">{titleOf(tile)}</span>
          <span class={['number', { words: number(tile) === words.notKnown }]}>{number(tile)}</span>
          {#if tile.key === 'known_holes'}<span class="label tile-note">{words.whichHoles}</span>{/if}
          {#if tile.key === 'since_last_visit' && number(tile) !== words.notKnown}<span class="label tile-note">{words.whichSince}</span>{/if}
          {#if uncheckedOf(tile, given.answers, view) > 0}<span class="label strong">{say(words.notChecked, { count: uncheckedOf(tile, given.answers, view) })}</span>{/if}
          {#if tile.key === 'since_last_visit' && view.changed.length > 0}<span class="label strong">{view.changed.length === 1 ? words.withoutQuestion.one : say(words.withoutQuestion.many, { count: view.changed.length })}</span>{/if}
          {#if tile.key === 'since_last_visit' && view.compared === null}<span class="label tile-blind">{words.nothingToCompare}</span>{/if}
          {#if isWide(tile) && blindOf(tile) !== null}<span class="label tile-blind"><Text text={blindOf(tile) ?? ''} /></span>{/if}
          {#if isWithoutImages(tile)}<span class="label tile-blind">{words.holesOnlyImages}</span>{/if}
        </button>
        <!-- Without an open question, the box on top says the doubt about that, and the tile points to it there. -->
        <!-- In a small tile a sentence would be many lines high. So it stands below the three, and says which one it is about. -->
        {#if doubt !== null && !(tile.key === 'open_questions' && isAllAnswered)}<p class="tile-doubt" id="doubt-{tile.key}"><b>{say(words.tileSays, { tile: titleOf(tile) })}</b> <Text text={doubt} /></p>{/if}
      {/each}
    </div>
  </div>
  {#if view.leftOut > 0}
    <p class="small left-out">{view.leftOut === 1 ? words.leftOut.one : say(words.leftOut.many, { count: view.leftOut })}</p>
  {/if}
  {#if openTile}
    <div class="behind box" role="region" aria-labelledby="behind-title" id="behind" transition:slide={quick()}>
      <div class="behind-head">
        <h3 id="behind-title">{titleOf(openTile)}</h3>
        <button type="button" class="link" onclick={() => ontile(openTile)}>{words.close}</button>
      </div>
      {#if openTile.key === 'since_last_visit'}<p class="small compared">{view.compared ? say(words.comparedOn, { when: when(view.compared.at) }) : words.nothingToCompare}</p>{/if}
      {#if blindOf(openTile) !== null}<p class="unchecked"><Text text={blindOf(openTile) ?? ''} /></p>{/if}
      {#if openTile.key === 'could_not_see'}
        {#each seen as [title, texts] (title)}
          {#if texts.length > 0}
            {#if view.seenInPart.length > 0 && view.couldNotSee.length > 0}<h4 class="since-title">{title}</h4>{/if}
            <ul class="lines">
              {#each texts as text, i (i)}<li class="line"><p><Text {text} /></p></li>{/each}
            </ul>
          {/if}
        {/each}
      {:else if openTile.key === 'since_last_visit'}
        {const shared = $derived(sharedBy(openTile.lines))}
        {@render atHead(shared)}
        {#each sinceParts as [since, title] (since)}
          {const lines = $derived(openTile.lines.filter(found => found.since === since))}
          {#if lines.length > 0}
            {#if title !== null}<h4 class="since-title">{title}</h4>{/if}
            <ul class="lines">
              {#each itemsOf(lines) as item (item[0].key)}{@render line(item, title === null ? 4 : 5, shared)}{/each}
            </ul>
          {/if}
          {#if since === 'new' && view.changed.length > 0}<Changes changed={view.changed} {onrow} />{/if}
        {/each}
      {:else}
        {const lines = $derived(linesOf(openTile, given.answers, view))}
        {const shared = $derived(sharedBy(lines))}
        {@render atHead(shared)}
        <ol class="lines">
          {#each itemsOf(lines) as item (item[0].key)}{@render line(item, 4, shared)}{/each}
        </ol>
      {/if}
      {#if countOf(openTile) === 0 && blindOf(openTile) === null && !(openTile.key === 'since_last_visit' && (view.compared === null || view.changed.length > 0))}
        <p>{openTile.key !== 'open_questions' ? words.none[openTile.key] : view.questions.length > 0 ? words.allAnswered : words.noQuestion}</p>
      {/if}
    </div>
  {/if}
</section>
