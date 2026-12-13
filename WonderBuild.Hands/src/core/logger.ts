/** Where log lines go: an editor's output panel, or nothing (the line is still written to the console). */
export interface LogSink {
  appendLine(value: string): void;
  /** Brings the log forward (an editor's output panel); a sink that cannot be shown leaves it out. */
  show?(preserveFocus?: boolean): void;
}

class Logger {
  private sink: LogSink | null = null;

  public init(sink: LogSink): void {
    this.sink = sink;
  }

  /** Opens the log for the user (a Details button), keeping the focus where it is. */
  public show(): void {
    this.sink?.show?.(true);
  }

  public info(scope: string, msg: string): void {
    this.write('INFO', scope, msg);
  }

  public warn(scope: string, msg: string): void {
    this.write('WARN', scope, msg);
  }

  public error(scope: string, msg: string): void {
    this.write('ERROR', scope, msg);
  }

  private write(level: string, scope: string, msg: string): void {
    const timestamp = new Date().toISOString().substring(11, 23);
    const formatted = `[${timestamp}] [${level}] [${scope}] ${msg}`;
    if (this.sink) {
      this.sink.appendLine(formatted);
    }
    console.log(formatted);
  }
}

export const logger = new Logger();
