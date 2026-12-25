using Bastion.Server.Data;

namespace Bastion.Server.Customers;

/// <param name="Site">Gesetzt auf der Seite eines Standorts: Neue Ansprechpartner gehören zu ihm, und nach dem Speichern geht es dorthin zurück.</param>
public sealed record ContactsView(Guid Customer, IReadOnlyList<CustomerContactEntity> Items, bool CanEdit, IReadOnlyList<(Guid Id, string Name)> Sites, Guid? Site = null);
