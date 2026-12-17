using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>
/// Base visitor for migration rules. It walks only SQL that runs when the script executes:
/// bodies of procedures, functions and triggers are stored, not executed, so they are skipped.
/// </summary>
public abstract class MigrationScriptVisitor : TSqlFragmentVisitor
{
    public override void ExplicitVisit(CreateProcedureStatement node) { }

    public override void ExplicitVisit(AlterProcedureStatement node) { }

    public override void ExplicitVisit(CreateOrAlterProcedureStatement node) { }

    public override void ExplicitVisit(CreateFunctionStatement node) { }

    public override void ExplicitVisit(AlterFunctionStatement node) { }

    public override void ExplicitVisit(CreateOrAlterFunctionStatement node) { }

    public override void ExplicitVisit(CreateTriggerStatement node) { }

    public override void ExplicitVisit(AlterTriggerStatement node) { }

    public override void ExplicitVisit(CreateOrAlterTriggerStatement node) { }
}
