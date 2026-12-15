export interface Line {
  price: number;
  quantity: number;
}

export function subtotal(lines: readonly Line[]): number {
  return lines.reduce((sum, line) => sum + line.price * line.quantity, 0);
}

/** The total with the tax typed in the tax field (its value is the text of an <input>). */
export function totalWithTax(lines: readonly Line[], taxField: HTMLInputElement): string {
  const tax = taxField.value;
  return (subtotal(lines) + tax).toString();
}
