import { readdir, readFile } from 'node:fs/promises';

const directory = new URL('../../../../../logs/observability/performance/', import.meta.url);
const files = await readdir(directory).catch(error => {
  if (error.code === 'ENOENT') return [];
  throw error;
});

console.log('## Discovery performance\n');
if (!files.length) {
  console.log('The audit produced no report. Check the failed step for startup diagnostics.');
}

const ms = value => Number.isFinite(value) ? `${Math.round(value).toLocaleString('en-US')} ms` : '—';
for (const file of files.filter(file => file.endsWith('.json'))) {
  const report = JSON.parse(await readFile(new URL(file, directory), 'utf8'));
  console.log(`Target \`${report.origin}\`. Full results are in the **atlas-discovery-performance** artifact.\n`);
  console.log('| k6 visitors | Requests | Failed | API p95 | First card | Median scroll wait | Server median | Pagination |');
  console.log('| ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |');
  for (const stage of report.stages) {
    const pagination = stage.browser?.pagination;
    const outcome = pagination ? pagination.map(sample => sample.outcome).join(', ') || 'No samples' : '—';
    console.log(`| ${stage.vus} | ${stage.api?.requests?.count ?? '—'} | ${stage.api?.failures ?? '—'} | ${ms(stage.api?.durationMs?.['p(95)'])} | ${ms(stage.browser?.firstCardMs)} | ${ms(stage.browserWaitMs?.p50)} | ${ms(stage.localCache?.cacheRequestMs?.p50)} | ${outcome} |`);
  }
}
