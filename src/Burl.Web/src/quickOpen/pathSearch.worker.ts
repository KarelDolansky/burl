import { PathIndex } from './pathIndex';
import type { PathSearchRequest, PathSearchResponse } from './pathSearchProtocol';

const index = new PathIndex();

addEventListener('message', (event: MessageEvent<PathSearchRequest>) => {
  const request = event.data;
  if (request.type === 'paths') {
    index.replace(request.paths);
    return;
  }
  const response: PathSearchResponse = { id: request.id, result: index.search(request.query, request.limit) };
  postMessage(response);
});
