import { logger } from '../../WonderBuild.Hands/src/core/logger';
import { serve } from './locatorServer';

// stdout carries only responses: the core's log lines go to stderr, once each.
logger.init({ appendLine: () => {} });
console.log = (...args: unknown[]) => {
  process.stderr.write(args.map(String).join(' ') + '\n');
};

serve(process.stdin, process.stdout).then(() => process.exit(0));
